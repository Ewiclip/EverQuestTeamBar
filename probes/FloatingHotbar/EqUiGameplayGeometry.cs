using System.Globalization;
using System.Text;
using Section = TeamBar.EqUiLayoutParser.Section;

namespace TeamBar;

// Project the gameplay HUD from a saved copy. These methods do not open files
// or interact with the running client.
internal static class EqUiGameplayGeometry
{
    private const string Windowed = "Windowed";
    private const int Reference = 4096;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Dictionary<string, string> Panels = CreatePanels();

    private static Dictionary<string, string> CreatePanels()
    {
        var result = new Dictionary<string, string>(Names)
        {
            ["PlayerWindow"] = "Player", ["TargetWindow"] = "Target",
            ["TargetOfTargetWindow"] = "Target’s target", ["GroupWindow"] = "Group",
            ["ExtendedTargetWnd"] = "Extended targets", ["MMGW_ManageWnd"] = "Mercenary",
            ["EQMainWnd"] = "EQ menu", ["CombatAbilityWnd"] = "Combat abilities",
            ["BuffWindow"] = "Effects", ["ShortDurationBuffWindow"] = "Songs",
            ["AuraWindow"] = "Auras", ["MainChat"] = "Main chat", ["HotButtonWnd"] = "Hotbar 1"
        };
        for (int n = 2; n <= 11; n++) result.Add($"HotButtonWnd{n}", $"Hotbar {n}");
        for (int n = 1; n <= 4; n++) result.Add($"Chat {n}", $"Chat {n}");
        return result;
    }

    internal static bool Includes(string section) => Panels.ContainsKey(section);

    internal static EqUiLayoutPreview Preview(string text, string layoutKey, int width, int height, bool useRestoreBounds = false)
        => Preview(EqUiLayoutParser.Parse(text), layoutKey, width, height, useRestoreBounds);

    internal static EqUiLayoutPreview Preview(EqUiLayoutDocument document, string layoutKey, int width, int height,
        bool useRestoreBounds = false)
    {
        ValidateSize(width, height);
        string key = document.LayoutKeys.FirstOrDefault(k => Names.Equals(k, layoutKey))
            ?? throw new ArgumentException("That saved layout is not present in this INI.", nameof(layoutKey));
        var sections = document.Sections.Where(s => Includes(s.Name) && s.Layouts.Contains(key)).ToArray();
        var projected = sections.Select(s => Project(s, key, width, height, useRestoreBounds)).ToArray();
        var preview = EqUiLayoutParser.Preview(document, projected, key, width, height, useRestoreBounds);
        var windows = preview.Windows.Select(window => window with { Label = Label(window.Section, document.ChatManager) }).ToArray();
        return preview with { Windows = windows };
    }

    private static string Label(string section, Section? manager)
    {
        string fallback = Panels[section];
        if (manager is null || manager.Duplicate || !section.StartsWith("Chat ", StringComparison.OrdinalIgnoreCase)) return fallback;
        string? Field(string key) => manager.Ambiguous.Contains(key) ? null : manager.Values.GetValueOrDefault(key);
        int panel = section[^1] - '0';
        if (!int.TryParse(Field("NumWindows"), out int count) || count is < 1 or > 128 ||
            !int.TryParse(Field("NumContainers"), out int containers) || panel >= containers) return fallback;
        // Container indices identify positions. A secondary tab has no rectangle
        // of its own and stale chat entries can outlive the current tab count.
        for (int i = 0; i < count; i++)
        {
            string prefix = $"ChatWindow{i}_";
            if (Field(prefix + "ContainerIndex") != panel.ToString(CultureInfo.InvariantCulture) ||
                Field(prefix + "ContainerTabIndex") != "0") continue;
            string? name = Field(prefix + "ContainerName");
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Chat ", StringComparison.OrdinalIgnoreCase))
                name = Field(prefix + "Name") ?? name;
            if (name is { Length: > 0 and <= 64 } && !name.Any(char.IsControl))
                return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return fallback;
    }

    private static Section Project(Section source, string key, int width, int height, bool restore)
    {
        // Use the ordinary parser's ambiguity, size, clipping and visibility
        // checks after projecting. Never change the shared parsed document.
        var s = new Section(source.Name) { Duplicate = source.Duplicate };
        s.Layouts.Add(key);
        s.Ambiguous.UnionWith(source.Ambiguous);
        s.Repeated.UnionWith(source.Repeated);
        foreach (var pair in source.Values) s.Values.Add(pair.Key, pair.Value);
        var values = s.Values;
        string prefix = restore ? "Restore" : "";
        string xKey = prefix + "XPos" + key, yKey = prefix + "YPos" + key;
        string wKey = prefix + "Width" + key, hKey = prefix + "Height" + key;
        string stateKey = StateKey(key);
        if (!restore && values.TryGetValue(stateKey, out var state))
        {
            if (s.Ambiguous.Contains(stateKey)) s.Ambiguous.Add(xKey);
            if (!TryModernBounds(state, width, height, out var box))
            {
                // Do not fall back to a classic rectangle that can be years out of date.
                values[xKey] = values[yKey] = values[wKey] = values[hKey] = "invalid";
                return s;
            }
            values[xKey] = Number(box.X); values[yKey] = Number(box.Y);
            values[wKey] = Number(box.Width); values[hKey] = Number(box.Height);
            return s;
        }
        if (!values.ContainsKey(xKey) || !values.ContainsKey(yKey)) return s;
        // Fixed sizes from the native EQ skin, only where EQ omits dimensions.
        if (Names.Equals(s.Name, "CombatAbilityWnd")) SupplySize(174, 150);
        if (Names.Equals(s.Name, "EQMainWnd")) SupplySize(52, 94);
        if (Names.Equals(key, Windowed))
        {
            DecodeAxis(xKey, wKey, width);
            DecodeAxis(yKey, hKey, height);
        }
        return s;

        void SupplySize(int w, int h)
        {
            values.TryAdd(wKey, Number(w));
            values.TryAdd(hKey, Number(h));
        }
        void DecodeAxis(string positionKey, string lengthKey, int client)
        {
            if (TryInteger(values[positionKey], out int position) && position is >= -1000000 and <= 1000000 &&
                TryInteger(values.GetValueOrDefault(lengthKey), out int length) && length is >= 1 and <= EqUiLayoutParser.MaximumCanvasDimension)
                values[positionKey] = Number(Decode(position, length, client));
        }
    }

    // In Windowed mode EQ encodes the distance from one of three anchors
    // per axis on a 4096 reference surface. The panel center determines which
    // third it occupies. Preserve each axis independently, including odd sizes.
    private static int Anchor(int start, int length, int extent)
    {
        long center = 3L * (2L * start + length);
        return center < 2L * extent ? 0 : center > 4L * extent ? 2 : 1;
    }

    private static int Offset(int client, int anchor) => (int)Math.Round((Reference - client) * anchor / 2.0);
    private static int Decode(int encoded, int length, int client)
        => encoded - Offset(client, Anchor(encoded, length, Reference));

    private static string StateKey(string key)
        => Names.Equals(key, Windowed) ? "JS.RestoredIniState" : $"JS.Maximized{key}IniState";

    private static bool TryModernBounds(string state, int width, int height, out Rectangle box)
    {
        box = default;
        var parts = state.Split('|');
        if (parts.Length != 4) return false;
        Span<double> fields = stackalloc double[4];
        for (int i = 0; i < fields.Length; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out fields[i]) ||
                !double.IsFinite(fields[i])) return false;
        if (fields[0] is < 0 or > 1 || fields[1] is < 0 or > 1 ||
            fields[2] is < 1 or > EqUiLayoutParser.MaximumCanvasDimension ||
            fields[3] is < 1 or > EqUiLayoutParser.MaximumCanvasDimension) return false;
        int w = (int)fields[2], h = (int)fields[3];
        box = new(Origin(fields[0], width, w), Origin(fields[1], height, h), w, h);
        return true;
        static int Origin(double center, int client, int size) =>
            Math.Clamp((int)Math.Round(center * client - size / 2.0), 0, Math.Max(0, client - size));
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static bool TryInteger(string? input, out int value) =>
        int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static void ValidateSize(int width, int height)
    {
        if (width is < 1 or > EqUiLayoutParser.MaximumCanvasDimension || height is < 1 or > EqUiLayoutParser.MaximumCanvasDimension)
            throw new ArgumentOutOfRangeException(nameof(width), "Choose a known game client size between 1 and 32768 pixels per side.");
    }

    internal static string Synchronize(string text, string sourceKey, int sourceWidth, int sourceHeight,
        int maximizedWidth, int maximizedHeight, int windowedWidth, int windowedHeight)
    {
        ValidateSize(maximizedWidth, maximizedHeight);
        ValidateSize(windowedWidth, windowedHeight);
        bool fromWindowed = Names.Equals(sourceKey, Windowed);
        string maximum = $"{maximizedWidth}x{maximizedHeight}";
        if (fromWindowed ? sourceWidth != windowedWidth || sourceHeight != windowedHeight :
            !Names.Equals(sourceKey, maximum) || sourceWidth != maximizedWidth || sourceHeight != maximizedHeight)
            throw new InvalidDataException("Select the current saved layout and its measured client size before syncing.");
        string targetKey = fromWindowed ? maximum : Windowed;
        int targetWidth = fromWindowed ? maximizedWidth : windowedWidth;
        int targetHeight = fromWindowed ? maximizedHeight : windowedHeight;
        var document = EqUiLayoutParser.Parse(text);
        var preview = Preview(document, sourceKey, sourceWidth, sourceHeight);
        if (preview.HasErrors) throw new InvalidDataException("The saved layout contains invalid or ambiguous panel positions.");
        var sections = document.Sections.ToDictionary(s => s.Name, Names);
        var edits = new Dictionary<string, Dictionary<string, string>>(Names);
        foreach (var panel in preview.Windows)
        {
            if (panel.Visibility == EqUiWindowVisibility.Hidden || panel.Bounds is not { } rect) continue;
            if (panel.Offscreen) throw new InvalidDataException($"Move {panel.Label} into the source client area before syncing.");
            var section = sections[panel.Section];
            var fields = section.Values;
            bool modern = fields.TryGetValue(StateKey(sourceKey), out string? state);
            var changes = edits[panel.Section] = new(Names);
            int x = Transfer("XPos", rect.X, rect.Width, sourceWidth, targetWidth);
            int y = Transfer("YPos", rect.Y, rect.Height, sourceHeight, targetHeight);
            if (modern || fields.ContainsKey(StateKey(targetKey)))
            {
                // Recompute the center in the destination client. Keep the
                // original fractional skin dimensions when they are present.
                int left = fromWindowed ? x : Decode(x, rect.Width, targetWidth);
                int top = fromWindowed ? y : Decode(y, rect.Height, targetHeight);
                if (rect.Width > targetWidth || rect.Height > targetHeight)
                    throw new InvalidDataException($"{panel.Label} is too large for the other client size.");
                double cx = (Math.Clamp(left, 0, targetWidth - rect.Width) + rect.Width / 2.0) / targetWidth;
                double cy = (Math.Clamp(top, 0, targetHeight - rect.Height) + rect.Height / 2.0) / targetHeight;
                string dimensions = state is null ? Number(rect.Width) + "|" + Number(rect.Height) : string.Join('|', state.Split('|').Skip(2));
                changes[StateKey(targetKey)] = FormattableString.Invariant($"{cx:R}|{cy:R}|{dimensions}");
            }
            if (!modern || fields.ContainsKey("XPos" + sourceKey) || fields.ContainsKey("XPos" + targetKey))
            {
                changes["XPos" + targetKey] = Number(x);
                changes["YPos" + targetKey] = Number(y);
                if (fields.ContainsKey("Width" + sourceKey) || fields.ContainsKey("Width" + targetKey))
                    changes["Width" + targetKey] = Number(rect.Width);
                if (fields.ContainsKey("Height" + sourceKey) || fields.ContainsKey("Height" + targetKey))
                    changes["Height" + targetKey] = Number(rect.Height);
            }
            if (panel.Minimized is bool minimized) changes["Minimized" + targetKey] = minimized ? "1" : "0";
            if (changes.Keys.Any(section.Repeated.Contains))
                throw new InvalidDataException($"The destination has repeated geometry fields for {panel.Label}.");

            int Transfer(string name, int position, int length, int source, int target)
            {
                int encoded;
                if (fromWindowed && !modern) encoded = int.Parse(fields[name + sourceKey], CultureInfo.InvariantCulture);
                // Several anchors can describe the same pixel in one mode.
                // Reuse an existing encoding that already resolves to this
                // position, so repeated round trips don't introduce drift.
                else if (!fromWindowed && !modern &&
                    TryInteger(fields.GetValueOrDefault(name + Windowed), out int existing) &&
                    existing is >= -1000000 and <= 1000000 && Decode(existing, length, source) == position)
                    encoded = existing;
                else
                {
                    int anchor = Anchor(position, length, source);
                    encoded = position + Offset(source, anchor);
                    if (Decode(encoded, length, source) != position)
                        throw new InvalidDataException($"The saved {panel.Label} position cannot be represented safely in Windowed mode.");
                }
                return fromWindowed ? Decode(encoded, length, target) : encoded;
            }
        }
        if (edits.Count == 0) throw new InvalidDataException("No visible gameplay panel positions are available to sync.");
        string result = ApplyEdits(text, edits);
        var check = Preview(result, targetKey, targetWidth, targetHeight);
        if (check.HasErrors || check.Windows.Count(p => edits.ContainsKey(p.Section) && p.Bounds.HasValue && !p.Offscreen) != edits.Count)
            throw new InvalidDataException("One or more synchronized panels would be outside the destination or have invalid positions.");
        return result;
    }

    // Rewrite only destination values, preserving other keys, comments, line
    // endings, trailing whitespace, spelling and order. Missing keys are added
    // to the end of their section. Parsing and ambiguity checks happen first.
    private static string ApplyEdits(string text, Dictionary<string, Dictionary<string, string>> edits)
    {
        var result = new StringBuilder(text.Length);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n') ? "\n" : "\r";
        Dictionary<string, string>? active = null;
        string sectionName = "";
        for (int start = 0; start < text.Length;)
        {
            int end = text.IndexOfAny(['\r', '\n'], start);
            if (end < 0) end = text.Length;
            int next = end;
            if (next < text.Length && text[next] == '\r') next++;
            if (next < text.Length && text[next] == '\n') next++;
            var raw = text.AsSpan(start, end - start);
            var line = raw.TrimStart('\uFEFF').TrimStart();
            if (line.StartsWith("["))
            {
                int bracket = line.IndexOf(']');
                if (bracket < 2) throw new InvalidDataException("A saved UI section header is invalid.");
                AppendMissing();
                sectionName = line[1..bracket].Trim().ToString();
                edits.TryGetValue(sectionName, out active);
            }
            int equal = raw.IndexOf('=');
            if (active is not null && equal > 0 &&
                EqUiLayoutParser.LayoutOfKey(sectionName, raw[..equal].Trim().ToString(), out string key) is not null &&
                active.Remove(key, out var replacement))
            {
                var value = raw[(equal + 1)..];
                var trimmed = value.TrimStart();
                result.Append(raw[..(raw.Length - trimmed.Length)]).Append(replacement).Append(trimmed[trimmed.TrimEnd().Length..]);
            }
            else result.Append(raw);
            result.Append(text.AsSpan(end, next - end));
            start = next;
        }
        AppendMissing();
        return result.ToString();

        void AppendMissing()
        {
            if (active is null || active.Count == 0) return;
            bool terminated = result.Length > 0 && result[^1] is '\r' or '\n';
            if (!terminated) result.Append(newline);
            foreach (var (name, value) in active) result.Append(name).Append('=').Append(value).Append(newline);
            if (!terminated) result.Length -= newline.Length;
        }
    }
}
