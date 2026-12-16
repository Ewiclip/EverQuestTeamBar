using System.Globalization;
using System.Text.RegularExpressions;

namespace TeamBar;

internal enum EqUiWindowVisibility { Shown, Hidden, Unknown }

internal sealed record EqUiLayoutWindow(string Section, string Label, Rectangle? Bounds,
    EqUiWindowVisibility Visibility, bool? Minimized, bool Offscreen, bool PartlyOffscreen,
    string[] Warnings, string[] Errors)
{
    internal bool HasErrors => Errors.Length != 0;
    internal bool HasIssues => HasErrors || Warnings.Length != 0;
}

internal sealed record EqUiLayoutPreview(string LayoutKey, int CanvasWidth, int CanvasHeight,
    bool UseRestoreBounds, EqUiLayoutWindow[] Windows, string[] Warnings, string[] Errors)
{
    internal bool HasErrors => Errors.Length != 0 || Windows.Any(window => window.HasErrors);
    internal bool HasIssues => HasErrors || Warnings.Length != 0 || Windows.Any(window => window.HasIssues);
    internal bool HasUsableWindows => Windows.Any(window => window.Bounds.HasValue);
}

internal sealed class EqUiLayoutDocument
{
    internal string? Skin { get; }
    internal string[] LayoutKeys { get; }
    internal string[] Warnings { get; }
    internal string[] Errors { get; }
    internal bool HasErrors => Errors.Length != 0;
    private readonly EqUiLayoutParser.Section[] sections;
    internal IReadOnlyList<EqUiLayoutParser.Section> Sections => sections;
    internal EqUiLayoutParser.Section? ChatManager { get; }

    internal EqUiLayoutDocument(string? skin, string[] keys, string[] warnings, string[] errors,
        EqUiLayoutParser.Section[] sections, EqUiLayoutParser.Section? chatManager)
    { Skin = skin; LayoutKeys = keys; Warnings = warnings; Errors = errors; this.sections = sections; ChatManager = chatManager; }

    // Restore* values describe an alternative saved rectangle. They are never
    // inferred from the desktop window's maximized/restored state.
    internal EqUiLayoutPreview Preview(string layoutKey, int canvasWidth, int canvasHeight, bool useRestoreBounds = false)
        => EqUiLayoutParser.Preview(this, sections, layoutKey, canvasWidth, canvasHeight, useRestoreBounds);
}

// This parser only describes saved INI geometry. It does not evaluate XML,
// infer fixed skin dimensions, translate coordinates, or read/write any files.
internal static class EqUiLayoutParser
{
    internal const int MaximumTextLength = 8 * 1024 * 1024;
    internal const int MaximumCanvasDimension = 32768;
    private const int MaximumLineLength = 16384, MaximumSections = 4096, MaximumEntries = 150000;
    private const int MaximumCoordinate = 1000000;
    private static readonly string[] GeometryNames = ["RestoreXPos", "RestoreYPos", "RestoreWidth", "RestoreHeight", "XPos", "YPos", "Width", "Height", "Minimized"];
    private static readonly Regex Dimensions = new(@"^([0-9]{1,5})x([0-9]{1,5})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex WordBoundary = new(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Za-z])(?=[0-9])", RegexOptions.CultureInvariant);

    internal sealed class Section(string name)
    {
        internal string Name { get; } = name;
        internal Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> Ambiguous { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> Repeated { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> Layouts { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal bool Duplicate;
    }

    internal static EqUiLayoutDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumTextLength) throw new InvalidDataException("The UI INI exceeds the 8 MiB preview limit.");
        if (text.Contains('\0')) throw new InvalidDataException("The decoded UI INI contains a NUL character.");
        var sections = new Dictionary<string, Section>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var errors = new List<string>();
        var layouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Section? section = null;
        int entries = 0, ignoredLines = 0;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            if (raw.Length > MaximumLineLength) throw new InvalidDataException("A UI INI line exceeds the preview limit.");
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                int end = line.IndexOf(']');
                string trailing = end >= 0 ? line[(end + 1)..].TrimStart() : "";
                if (end < 2 || end > 129 || trailing.Length != 0 && trailing[0] is not (';' or '#'))
                { errors.Add("An invalid INI section header cannot be previewed."); section = null; continue; }
                string name = line[1..end].Trim();
                if (name.Length == 0 || name.Any(char.IsControl))
                { errors.Add("An invalid INI section name cannot be previewed."); section = null; continue; }
                if (!sections.TryGetValue(name, out section))
                {
                    if (sections.Count >= MaximumSections) throw new InvalidDataException("The UI INI has too many sections to preview.");
                    sections.Add(name, section = new(name));
                }
                else section.Duplicate = true;
                continue;
            }
            if (++entries > MaximumEntries) throw new InvalidDataException("The UI INI has too many entries to preview.");
            int separator = line.IndexOf('=');
            if (separator <= 0 || section is null) { ignoredLines++; continue; }
            string key = line[..separator].Trim(), value = line[(separator + 1)..].Trim();
            string? layout = LayoutOfKey(section.Name, key, out string canonicalKey);
            bool relevant = layout is not null || key.Equals("Show", StringComparison.OrdinalIgnoreCase) ||
                section.Name.Equals("Main", StringComparison.OrdinalIgnoreCase) && key.Equals("UISkin", StringComparison.OrdinalIgnoreCase) ||
                section.Name.Equals("ChatManager", StringComparison.OrdinalIgnoreCase) && IsChatHeading(key);
            if (!relevant) continue;
            key = canonicalKey;
            if (layout is not null) { section.Layouts.Add(layout); layouts.Add(layout); }
            if (!section.Values.TryAdd(key, value))
            {
                section.Repeated.Add(key);
                if (!string.Equals(section.Values[key], value, StringComparison.Ordinal)) section.Ambiguous.Add(key);
            }
        }
        if (ignoredLines > 0) warnings.Add($"{ignoredLines} entries outside a section or without a key/value pair were ignored.");
        string? skin = null;
        if (sections.TryGetValue("Main", out var main))
        {
            if (main.Duplicate || main.Ambiguous.Contains("UISkin")) errors.Add("The UI skin is ambiguous because [Main] or UISkin is repeated with conflicting data.");
            else if (main.Values.TryGetValue("UISkin", out var value) && value.Length > 0 && value.Length <= 128 && !value.Any(char.IsControl)) skin = value;
            else warnings.Add("The saved UI skin is missing or invalid.");
            if (main.Repeated.Contains("UISkin") && !main.Ambiguous.Contains("UISkin")) warnings.Add("UISkin is repeated with the same value.");
        }
        else warnings.Add("The saved UI skin is not recorded in [Main].");
        if (layouts.Count == 0) errors.Add("No supported saved UI layout geometry was found.");
        return new(skin, layouts.OrderBy(key => key == "Windowed" ? 0 : 1).ThenBy(key => key, StringComparer.Ordinal).ToArray(),
            warnings.Distinct().ToArray(), errors.Distinct().ToArray(), sections.Values.Where(s => s.Layouts.Count > 0).ToArray(),
            sections.GetValueOrDefault("ChatManager"));
    }

    private static bool IsChatHeading(string key) =>
        key.Equals("NumWindows", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("NumContainers", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("ChatWindow", StringComparison.OrdinalIgnoreCase) &&
        (key.EndsWith("_Name", StringComparison.OrdinalIgnoreCase) ||
         key.EndsWith("_ContainerName", StringComparison.OrdinalIgnoreCase) ||
         key.EndsWith("_ContainerIndex", StringComparison.OrdinalIgnoreCase) ||
         key.EndsWith("_ContainerTabIndex", StringComparison.OrdinalIgnoreCase));

    internal static bool TryGetLayoutSize(string layoutKey, out Size size)
    {
        size = Size.Empty;
        var match = Dimensions.Match(layoutKey);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int height) ||
            width is < 1 or > MaximumCanvasDimension || height is < 1 or > MaximumCanvasDimension) return false;
        size = new(width, height);
        return true;
    }

    // The picker enumerates layouts across the entire INI, including modern
    // windows whose geometry the gameplay preview does not interpret.
    internal static string ForPicker(string text, string layoutKey)
    {
        var result = new System.Text.StringBuilder(text.Length);
        for (int start = 0; start < text.Length;)
        {
            int end = text.IndexOfAny(['\r', '\n'], start);
            if (end < 0) end = text.Length;
            int next = end;
            if (next < text.Length && text[next] == '\r') next++;
            if (next < text.Length && text[next] == '\n') next++;
            var line = text.AsSpan(start, end - start);
            int equals = line.IndexOf('=');
            string? mode = equals > 0
                ? LayoutOfKey(line[..equals].Trim().ToString(), out _, includeModern: true) : null;
            if (mode is null || mode == layoutKey) result.Append(text, start, next - start);
            start = next;
        }
        string filtered = result.ToString();
        if (Parse(filtered).LayoutKeys is not [var only] || only != layoutKey)
            throw new InvalidDataException($"EQ has no saved {layoutKey} layout. Let EQ save the current UI and refresh the preview.");
        return filtered;
    }

    internal static string? LayoutOfKey(string sectionName, string key, out string canonicalKey)
        => LayoutOfKey(key, out canonicalKey, sectionName.Equals("GroupWindow", StringComparison.OrdinalIgnoreCase) ||
            sectionName.Equals("TargetOfTargetWindow", StringComparison.OrdinalIgnoreCase));

    private static string? LayoutOfKey(string key, out string canonicalKey, bool includeModern)
    {
        canonicalKey = key;
        // The new UI engine stores these two gameplay panels as normalized
        // centers. Keep their state alongside any legacy rectangle.
        if (includeModern)
        {
            if (key.Equals("JS.RestoredIniState", StringComparison.OrdinalIgnoreCase)) return "Windowed";
            const string jsPrefix = "JS.Maximized", jsSuffix = "IniState";
            if (key.Length > jsPrefix.Length + jsSuffix.Length &&
                key.StartsWith(jsPrefix, StringComparison.OrdinalIgnoreCase) && key.EndsWith(jsSuffix, StringComparison.OrdinalIgnoreCase) &&
                TryGetLayoutSize(key[jsPrefix.Length..^jsSuffix.Length], out var dimensions))
            {
                string layout = $"{dimensions.Width}x{dimensions.Height}";
                canonicalKey = jsPrefix + layout + jsSuffix;
                return layout;
            }
        }
        foreach (string prefix in GeometryNames)
        {
            if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string suffix = key[prefix.Length..];
            string? layout = suffix.Equals("Windowed", StringComparison.OrdinalIgnoreCase) ? "Windowed" :
                TryGetLayoutSize(suffix, out var size) ? $"{size.Width}x{size.Height}" : null;
            if (layout is null) continue;
            canonicalKey = prefix + layout;
            return layout;
        }
        return null;
    }

    internal static EqUiLayoutPreview Preview(EqUiLayoutDocument document, Section[] sections,
        string layoutKey, int canvasWidth, int canvasHeight, bool restore)
    {
        if (canvasWidth is < 1 or > MaximumCanvasDimension || canvasHeight is < 1 or > MaximumCanvasDimension)
            throw new ArgumentOutOfRangeException(nameof(canvasWidth), "Choose a known game client size between 1 and 32768 pixels per side.");
        string? key = document.LayoutKeys.FirstOrDefault(k => k.Equals(layoutKey, StringComparison.OrdinalIgnoreCase));
        if (key is null) throw new ArgumentException("That saved layout is not present in this INI.", nameof(layoutKey));
        var warnings = new List<string>(document.Warnings);
        if (TryGetLayoutSize(key, out var sourceSize) && (sourceSize.Width != canvasWidth || sourceSize.Height != canvasHeight))
            warnings.Add($"Saved for {sourceSize.Width}×{sourceSize.Height}; preview canvas is {canvasWidth}×{canvasHeight}. Positions are shown unchanged; EQ may adjust them when loading.");
        if (restore) warnings.Add("Showing the saved Restore rectangles. These are not a prediction of EQ's normal or maximized desktop mode.");
        var windows = sections.Select(section => Window(section, key, canvasWidth, canvasHeight, restore)).ToArray();
        if (windows.All(window => !window.Bounds.HasValue)) warnings.Add("No complete window rectangles are available for this selection. Fixed skin dimensions are not inferred.");
        return new(key, canvasWidth, canvasHeight, restore, windows, warnings.ToArray(), document.Errors);
    }

    private static EqUiLayoutWindow Window(Section section, string key, int canvasWidth, int canvasHeight, bool restore)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        EqUiWindowVisibility visibility = EqUiWindowVisibility.Unknown;
        if (TryBoolean("Show", out bool? shown)) visibility = shown == true ? EqUiWindowVisibility.Shown : EqUiWindowVisibility.Hidden;
        else warnings.Add("Saved visibility is unknown; this window may be hidden or opened only when needed.");
        TryBoolean("Minimized" + key, out bool? minimized);
        string prefix = restore ? "Restore" : "";
        string[] geometry = [prefix + "XPos" + key, prefix + "YPos" + key, prefix + "Width" + key, prefix + "Height" + key];
        Rectangle? bounds = null;
        if (section.Duplicate) errors.Add("This section is repeated. Its geometry is ambiguous and is not drawn.");
        else if (geometry.Any(section.Ambiguous.Contains)) errors.Add("Conflicting copies of a geometry key make this rectangle ambiguous; it is not drawn.");
        else if (geometry.Any(k => !section.Values.ContainsKey(k)))
        {
            warnings.Add(section.Layouts.Contains(key)
                ? "Incomplete saved rectangle. A skin may supply fixed dimensions; the preview does not guess them."
                : "No geometry is saved for this layout. EQ may use a skin default or another saved position.");
        }
        else
        {
            int[] values = new int[4];
            bool parsed = true;
            for (int i = 0; i < geometry.Length; i++)
                parsed &= int.TryParse(section.Values[geometry[i]], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]);
            if (!parsed || values[0] is < -MaximumCoordinate or > MaximumCoordinate || values[1] is < -MaximumCoordinate or > MaximumCoordinate ||
                values[2] is < 1 or > MaximumCanvasDimension || values[3] is < 1 or > MaximumCanvasDimension)
                errors.Add("Saved coordinates or dimensions are invalid or outside the supported preview range.");
            else bounds = new(values[0], values[1], values[2], values[3]);
            if (geometry.Any(section.Repeated.Contains)) warnings.Add("A geometry key is repeated; identical copies are shown once.");
        }
        bool offscreen = false, partly = false;
        if (bounds is { } rect)
        {
            long right = (long)rect.X + rect.Width, bottom = (long)rect.Y + rect.Height;
            offscreen = right <= 0 || bottom <= 0 || rect.X >= canvasWidth || rect.Y >= canvasHeight;
            partly = !offscreen && (rect.X < 0 || rect.Y < 0 || right > canvasWidth || bottom > canvasHeight);
            if (offscreen) warnings.Add("Entirely outside the preview canvas.");
            else if (partly) warnings.Add("Partly outside the preview canvas.");
        }
        if (minimized == true && !restore) warnings.Add("Saved as minimized; the visible shape may differ from this rectangle.");
        return new(section.Name, FriendlyName(section.Name), bounds, visibility, minimized, offscreen, partly,
            warnings.Distinct().ToArray(), errors.Distinct().ToArray());

        bool TryBoolean(string name, out bool? value)
        {
            value = null;
            if (section.Duplicate || section.Ambiguous.Contains(name)) { errors.Add($"Saved {name} is ambiguous."); return false; }
            if (!section.Values.TryGetValue(name, out string? raw)) return false;
            if (raw is "1" or "0") { value = raw == "1"; return true; }
            if (bool.TryParse(raw, out bool boolean)) { value = boolean; return true; }
            warnings.Add($"Saved {name} is invalid.");
            return false;
        }
    }

    private static string FriendlyName(string name) => name switch
    {
        "MainChat" => "Main chat", "CastSpellWnd" => "Spell gems", "SpellBookWnd" => "Spell book",
        "BuffWindow" => "Buffs", "ShortDurationBuffWindow" => "Short duration buffs", "ExtendedTargetWnd" => "Extended targets",
        "TargetOfTargetWindow" => "Target of target", "PlayerWindow" => "Player", "TargetWindow" => "Target", "GroupWindow" => "Group",
        _ => WordBoundary.Replace(Regex.Replace(name, @"(?:Window|Wnd)$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), " ")
    };
}
