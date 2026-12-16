using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TeamBar;

internal sealed record EqUiSourceIdentity(string Character, string Server, string? Persona, string FileName);
internal sealed record EqUiProfileSource(EqUiSourceIdentity Identity, string Installation, string UiSkin,
    string SourcePath, string Text, byte[] Bytes, string Sha256, DateTimeOffset LastWriteUtc);
internal sealed record EqUiProfileMetadata(int Version, string Id, string Name, string Character, string Server,
    string? Persona, string Installation, string UiSkin, string SourceFileName, string Sha256,
    DateTimeOffset CapturedAtUtc, DateTimeOffset SourceLastWriteUtc, int? ClientWidth, int? ClientHeight)
{
    public EqUiSyncSettings? Sync { get; init; }
    public string? OriginalSha256 { get; init; }
    public bool NamedBackup { get; init; }
    public string? ExportLayoutKey { get; init; }
}
internal sealed record EqUiSavedProfile(EqUiProfileMetadata Metadata, string Text);
internal sealed record EqUiPreparedProfile(EqUiProfileMetadata Metadata, string Path, string FileName);

// These are independent, immutable copies of EQ's last saved UI files. They are
// not proof that EQ has flushed its current in-memory positions to disk. Applying
// uses a separate generated file; this store never replaces an active UI INI.
internal sealed class EqUiProfileStore
{
    internal const int MaximumIniBytes = 4 * 1024 * 1024;
    private const int MaximumMetadataBytes = 32 * 1024, MaximumProfiles = 2048;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = false };
    private static readonly Regex SourceName = new(
        @"\AUI_(?<character>[A-Za-z][A-Za-z0-9]{0,63})_(?<server>[A-Za-z][A-Za-z0-9]{0,63})(?:_(?<persona>WAR|CLR|PAL|RNG|SHD|DRU|MNK|BRD|ROG|SHM|NEC|WIZ|MAG|ENC|BST|BER))?\.ini\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private readonly Func<string, string> validateInstallation;
    private static readonly object ExportLock = new();
    internal string RootDirectory { get; }
    internal string[] ListWarnings { get; private set; } = [];

    internal EqUiProfileStore(string? rootDirectory = null, Func<string, string>? validateInstallation = null)
    {
        RootDirectory = ProfileMigration.SafeFullPath(rootDirectory ??
            System.IO.Path.Combine(InstalledAppData.DataDirectory, "eq-ui-profiles"));
        this.validateInstallation = validateInstallation ?? ScreenInstallation.Validate;
    }

    internal static EqUiSourceIdentity Identify(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName != System.IO.Path.GetFileName(fileName) || EqUiNamedCopy.IsGenerated(fileName))
            throw new InvalidDataException("Choose a character UI INI file, without a directory in its name.");
        var match = SourceName.Match(fileName);
        if (!match.Success) throw new InvalidDataException("Choose UI_Character_Server.ini or UI_Character_Server_CLASS.ini. Shared files and generated snapshots are not character source files.");
        return new(match.Groups["character"].Value, match.Groups["server"].Value,
            match.Groups["persona"].Success ? match.Groups["persona"].Value.ToUpperInvariant() : null, fileName);
    }

    internal EqUiProfileSource Inspect(string sourcePath)
    {
        string source = ProfileMigration.SafeFullPath(sourcePath);
        var identity = Identify(System.IO.Path.GetFileName(source));
        string installation = ValidatedInstallation(System.IO.Path.GetDirectoryName(source)!);
        if (!ScreenInstallation.Same(System.IO.Path.GetDirectoryName(source)!, installation))
            throw new InvalidDataException("The UI file is outside its verified EQ installation.");
        byte[] bytes = ReadBounded(source, MaximumIniBytes);
        string text = Decode(bytes);
        var parsed = EqUiLayoutParser.Parse(text);
        if (parsed.LayoutKeys.Length == 0) throw new InvalidDataException("The selected INI has no saved UI layout positions to preview.");
        return new(identity, installation, parsed.Skin ?? "", source, text, bytes, Hash(bytes),
            new DateTimeOffset(File.GetLastWriteTimeUtc(source), TimeSpan.Zero));
    }

    internal EqUiSavedProfile Save(string name, string sourcePath, int? clientWidth = null, int? clientHeight = null)
        => Save(name, Inspect(sourcePath), clientWidth, clientHeight);

    internal EqUiSavedProfile Save(string name, EqUiProfileSource source, int? clientWidth = null, int? clientHeight = null,
        EqUiSyncSettings? sync = null, bool namedBackup = false, string? exportLayoutKey = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        name = CleanName(name);
        ValidateDimensions(clientWidth, clientHeight);
        // A preview of an older disk version must not silently save a newer file.
        var current = Inspect(source.SourcePath);
        if (current.Sha256 != source.Sha256 || !current.Bytes.AsSpan().SequenceEqual(source.Bytes) ||
            current.Identity != source.Identity || !ScreenInstallation.Same(current.Installation, source.Installation))
            throw new IOException("EQ saved a different UI file after the preview was opened. Refresh the preview before saving.");
        byte[] payload = current.Bytes;
        if (sync is not null)
        {
            sync.Validate(clientWidth, clientHeight);
            string sourceMode = sync.ForMode("", sync.SourceMaximized).LayoutKey;
            if (exportLayoutKey is not null && exportLayoutKey != sourceMode)
                throw new InvalidDataException("Use the current window mode as the source for sync.");
            exportLayoutKey = sourceMode;
            payload = EncodeLike(current.Bytes, sync.Render(current.Text));
        }
        if (exportLayoutKey is not null && !EqUiLayoutParser.Parse(current.Text).LayoutKeys.Contains(exportLayoutKey))
            throw new InvalidDataException("EQ has not saved the selected layout. Let EQ save the current UI and refresh the preview.");
        ProfileMigration.EnsureSafeDirectory(RootDirectory);
        if (Directory.EnumerateDirectories(RootDirectory).Take(MaximumProfiles + 1).Count() >= MaximumProfiles)
            throw new InvalidDataException("The saved UI profile limit has been reached.");
        string id = Guid.NewGuid().ToString("N");
        string pending = Child(".creating-" + id);
        if (Directory.Exists(pending)) throw new IOException("A UI snapshot with this temporary name already exists.");
        ProfileMigration.EnsureSafeDirectory(pending);
        var metadata = new EqUiProfileMetadata(1, id, name, current.Identity.Character, current.Identity.Server,
            current.Identity.Persona, current.Installation, current.UiSkin, current.Identity.FileName, Hash(payload),
            DateTimeOffset.UtcNow, current.LastWriteUtc, clientWidth, clientHeight)
            { Sync = sync, OriginalSha256 = sync is null ? null : current.Sha256, NamedBackup = namedBackup,
                ExportLayoutKey = exportLayoutKey };
        // The human-readable backup is always the untouched source, including for
        // synced saves. Each snapshot has its own ID so names can be reused.
        WriteNew(Path.Combine(pending, BackupName(metadata)), current.Bytes);
        if (sync is not null) WriteNew(Path.Combine(pending, "layout.ini"), payload);
        WriteNew(ProfileMigration.SafeFullPath(System.IO.Path.Combine(pending, "profile.json")), JsonSerializer.SerializeToUtf8Bytes(metadata, Json));
        // Rename commits the complete pair. Interrupted copies remain separate
        // from listed profiles and are never mistaken for a known-good snapshot.
        Directory.Move(pending, ProfileDirectory(id));
        return Load(id);
    }

    internal EqUiProfileMetadata[] List()
    {
        ProfileMigration.SafeFullPath(RootDirectory);
        if (!Directory.Exists(RootDirectory)) { ListWarnings = []; return []; }
        var result = new List<EqUiProfileMetadata>();
        var warnings = new List<string>();
        int visited = 0;
        foreach (string directory in Directory.EnumerateDirectories(RootDirectory))
        {
            if (++visited > MaximumProfiles) { warnings.Add("Only the first 2,048 saved UI entries were inspected."); break; }
            string id = System.IO.Path.GetFileName(directory);
            if (id.StartsWith(".creating-", StringComparison.Ordinal))
            { warnings.Add("An incomplete UI snapshot was preserved; it is not available for loading."); continue; }
            if (!ValidId(id)) { warnings.Add("An unrecognized UI profile folder was ignored."); continue; }
            try { result.Add(ReadMetadata(id)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
            { warnings.Add($"A saved UI profile could not be read ({id[..8]}): {error.Message}"); }
        }
        ListWarnings = warnings.ToArray();
        return result.OrderByDescending(p => p.CapturedAtUtc).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
    }

    internal EqUiSavedProfile Load(string id)
    {
        var (metadata, bytes) = ReadVerified(id);
        string text = Decode(bytes);
        var parsed = EqUiLayoutParser.Parse(text);
        if (parsed.LayoutKeys.Length == 0 || !string.Equals(parsed.Skin ?? "", metadata.UiSkin, StringComparison.Ordinal))
            throw new InvalidDataException("Saved UI contents do not match their profile metadata.");
        return new(metadata, text);
    }

    // Export is explicit. Automatic rollback snapshots never create entries in EQ's picker.
    // Commit the Team Bar backup first, so an unwritable EQ directory can be retried independently.
    internal string ExportNamed(string id, string? legacyLayoutKey = null)
    {
        lock (ExportLock) return ExportNamedCore(id, legacyLayoutKey);
    }

    private string ExportNamedCore(string id, string? legacyLayoutKey)
    {
        var (metadata, full) = ReadVerified(id);
        if (!ScreenInstallation.Same(metadata.Installation, ValidatedInstallation(metadata.Installation)))
            throw new InvalidDataException("The UI copy must stay in its original EQ installation.");
        string text = Decode(full);
        string? mode = metadata.ExportLayoutKey ?? metadata.Sync?.ForMode("", metadata.Sync.SourceMaximized).LayoutKey ?? legacyLayoutKey;
        if (mode is null)
        {
            // Older snapshots recorded only the measured size. Use the same
            // default as their preview unless the user chose a layout there.
            var keys = EqUiLayoutParser.Parse(text).LayoutKeys;
            string size = $"{metadata.ClientWidth}x{metadata.ClientHeight}";
            mode = keys.Contains(size) ? size : keys.Contains("Windowed") ? "Windowed" : keys is [var only] ? only
                : throw new InvalidDataException("Choose the saved layout to copy to EQ.");
        }
        string filtered = EqUiLayoutParser.ForPicker(text, mode);
        byte[] bytes = filtered == text ? full : EncodeLike(full, filtered);
        var export = metadata with { Sha256 = Hash(bytes) };
        string receipt = ProfileMigration.SafeFullPath(Path.Combine(ProfileDirectory(id), "eq-copy.txt"));
        if (File.Exists(receipt))
        {
            string existing = ExportName(metadata)!;
            string path = ProfileMigration.SafeFullPath(Path.Combine(metadata.Installation, existing));
            if (File.Exists(path))
            {
                var existingBytes = ReadBounded(path, MaximumIniBytes);
                if (existingBytes.AsSpan().SequenceEqual(bytes)) return existing;
                // Explicit re-export can narrow a previous full-file export.
                // Require both the original receipt and the exact verified bytes.
                if (metadata.ExportLayoutKey is not null || !existingBytes.AsSpan().SequenceEqual(full))
                    throw new IOException("The EQ copy changed. Save a new named layout to keep both versions.");
                NarrowLegacyCopy(path, metadata.Sha256, bytes);
                return existing;
            }
            string created = EqUiNamedCopy.Publish(export, bytes);
            if (created != existing) File.WriteAllText(receipt, created, new UTF8Encoding(false));
            return created;
        }
        string name = EqUiNamedCopy.Publish(export, bytes);
        WriteNew(receipt, Encoding.UTF8.GetBytes(name));
        return name;
    }

    private static void NarrowLegacyCopy(string path, string expectedHash, byte[] filtered)
    {
        string temp = ProfileMigration.SafeFullPath(Path.Combine(Path.GetDirectoryName(path)!, $".team-bar-{Guid.NewGuid():N}.tmp"));
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(filtered);
                file.Flush(flushToDisk: true);
            }
            // Deny writers through the atomic rename. The verified original
            // remains available in the profile even if EQ is later removed.
            using var original = new FileStream(ProfileMigration.SafeFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (original.Length > MaximumIniBytes || !Convert.ToHexString(SHA256.HashData(original)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The EQ copy changed during export. It was left untouched.");
            File.Replace(temp, path, null);
            created = false;
        }
        finally { if (created) File.Delete(ProfileMigration.SafeFullPath(temp)); }
    }

    internal string? ExportName(EqUiProfileMetadata metadata)
    {
        string path = ProfileMigration.SafeFullPath(Path.Combine(ProfileDirectory(metadata.Id), "eq-copy.txt"));
        if (!File.Exists(path)) return null;
        string name = Encoding.UTF8.GetString(ReadBounded(path, 512));
        if (!EqUiNamedCopy.Matches(name, metadata.Name, Identify(metadata.SourceFileName)))
            throw new InvalidDataException("The saved EQ copy name is invalid.");
        return name;
    }

    internal EqUiPreparedProfile Prepare(string id, string installation)
    {
        var (metadata, bytes) = ReadVerified(id);
        var parsed = EqUiLayoutParser.Parse(Decode(bytes));
        if (parsed.LayoutKeys.Length == 0 || !string.Equals(parsed.Skin ?? "", metadata.UiSkin, StringComparison.Ordinal))
            throw new InvalidDataException("Saved UI contents do not match their profile metadata.");
        string target = ValidatedInstallation(installation);
        if (!ScreenInstallation.Same(metadata.Installation, target))
            throw new InvalidDataException("This UI profile belongs to a different EQ installation. Save a profile from the selected character's current installation.");
        string name = $"UI_TeamBar_{metadata.Id}_{metadata.Server}.ini";
        string path = ProfileMigration.SafeFullPath(System.IO.Path.Combine(target, name));
        if (!ScreenInstallation.Same(System.IO.Path.GetDirectoryName(path)!, target))
            throw new InvalidDataException("The prepared UI file is outside the EQ installation.");
        if (!File.Exists(path))
        {
            try { WriteNew(path, bytes); }
            catch (IOException) when (File.Exists(path))
            {
                // A concurrent caller may have staged the same immutable copy.
                // Verify it below. A different existing file is never overwritten.
            }
        }
        if (!ReadBounded(path, MaximumIniBytes).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("The prepared UI filename already contains different data. It was left untouched.");
        return new(metadata, path, name);
    }

    internal static string BackupName(EqUiProfileMetadata metadata) => metadata.NamedBackup
        ? EqUiNamedCopy.FileName(metadata.Name, Identify(metadata.SourceFileName))
        : metadata.Sync is null ? "layout.ini" : "original.ini";

    private (EqUiProfileMetadata Metadata, byte[] Bytes) ReadVerified(string id)
    {
        var metadata = ReadMetadata(id);
        string payloadName = metadata.Sync is null ? BackupName(metadata) : "layout.ini";
        byte[] bytes = ReadBounded(Path.Combine(ProfileDirectory(id), payloadName), MaximumIniBytes);
        if (!Hash(bytes).Equals(metadata.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("The saved UI snapshot was changed or damaged. Its integrity check failed.");
        if (metadata.Sync is not null)
        {
            byte[] original = ReadBounded(Path.Combine(ProfileDirectory(id), BackupName(metadata)), MaximumIniBytes);
            if (Hash(original) != metadata.OriginalSha256)
                throw new InvalidDataException("The original, pre-sync backup was changed or damaged.");
        }
        return (metadata, bytes);
    }

    private EqUiProfileMetadata ReadMetadata(string id)
    {
        byte[] bytes = ReadBounded(ProfileMigration.SafeFullPath(System.IO.Path.Combine(ProfileDirectory(id), "profile.json")), MaximumMetadataBytes);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid saved UI metadata.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in document.RootElement.EnumerateObject())
            if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate saved UI metadata fields are not supported.");
        var value = document.Deserialize<EqUiProfileMetadata>(Json) ?? throw new InvalidDataException("Empty saved UI metadata.");
        if (value.Version != 1 || value.Id != id || CleanName(value.Name) != value.Name ||
            value.Sha256 is not { Length: 64 } || value.Sha256.Any(c => !char.IsAsciiHexDigit(c) || char.IsUpper(c)))
            throw new InvalidDataException("Invalid saved UI identity or integrity metadata.");
        var identity = Identify(value.SourceFileName);
        if (identity.Character != value.Character || identity.Server != value.Server || identity.Persona != value.Persona ||
            value.Installation is not { Length: > 0 and <= 2048 } || !System.IO.Path.IsPathFullyQualified(value.Installation) ||
            value.UiSkin is null || value.UiSkin.Length > 200 || value.UiSkin.Any(char.IsControl) ||
            value.CapturedAtUtc == default || value.SourceLastWriteUtc == default)
            throw new InvalidDataException("Invalid saved UI character, installation, skin or timestamp.");
        // An unavailable installation may still be previewed. Staging separately
        // validates the current Live directory and requires an exact path match.
        if (!ScreenInstallation.Same(value.Installation, ProfileMigration.SafeFullPath(value.Installation)))
            throw new InvalidDataException("Invalid saved UI installation path.");
        ValidateDimensions(value.ClientWidth, value.ClientHeight);
        value.Sync?.Validate(value.ClientWidth, value.ClientHeight);
        if (value.ExportLayoutKey is { } mode &&
            (mode != "Windowed" && !EqUiLayoutParser.TryGetLayoutSize(mode, out _) ||
             value.Sync is { } sync && mode != sync.ForMode("", sync.SourceMaximized).LayoutKey))
            throw new InvalidDataException("The saved EQ copy mode is invalid.");
        if ((value.Sync is null) != (value.OriginalSha256 is null))
            throw new InvalidDataException("The UI sync backup metadata is incomplete.");
        return value;
    }

    private string ValidatedInstallation(string path)
        => ProfileMigration.SafeFullPath(validateInstallation(ProfileMigration.SafeFullPath(path)));

    private string ProfileDirectory(string id)
    {
        if (!ValidId(id)) throw new InvalidDataException("Invalid saved UI profile identifier.");
        return Child(id);
    }
    private string Child(string name)
    {
        ProfileMigration.SafeFullPath(RootDirectory);
        string full = ProfileMigration.SafeFullPath(System.IO.Path.Combine(RootDirectory, name));
        if (!full.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(RootDirectory) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The saved UI path is outside its store.");
        return full;
    }
    private static bool ValidId(string? id) => id is { Length: 32 } && id.All(c => char.IsAsciiHexDigit(c) && !char.IsUpper(c));
    private static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Enter a name for the saved UI layout.");
        string clean = name.Trim();
        if (clean.Length > 100 || clean.Any(char.IsControl)) throw new InvalidDataException("Use a UI profile name of at most 100 characters without control characters.");
        return clean;
    }
    private static void ValidateDimensions(int? width, int? height)
    {
        if (width.HasValue != height.HasValue || width is <= 0 or > 32768 || height is <= 0 or > 32768)
            throw new InvalidDataException("A saved client size must include both dimensions between 1 and 32,768 pixels.");
    }
    private static byte[] ReadBounded(string path, int limit)
    {
        ProfileMigration.SafeFullPath(path);
        // Deny writers and replacements for the brief read. A currently saving
        // client yields a sharing error rather than a torn snapshot.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 || file.Length > limit) throw new InvalidDataException("The UI file is empty or exceeds its supported size.");
        byte[] bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("The UI file changed during reading.");
        return bytes;
    }
    private static void WriteNew(string path, byte[] bytes)
    {
        ProfileMigration.SafeFullPath(path);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes); file.Flush(flushToDisk: true);
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static byte[] EncodeLike(byte[] original, string text)
    {
        Encoding encoding;
        if (original.AsSpan().StartsWith(Encoding.UTF8.Preamble)) encoding = new UTF8Encoding(true, true);
        else if (original.AsSpan().StartsWith(Encoding.Unicode.Preamble)) encoding = new UnicodeEncoding(false, true, true);
        else if (original.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) encoding = new UnicodeEncoding(true, true, true);
        else
        {
            encoding = new UTF8Encoding(false, true);
            try { encoding.GetCharCount(original); }
            catch (DecoderFallbackException)
            {
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252,
                    EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    ?? throw new InvalidDataException("Windows-1252 support is unavailable.");
            }
        }
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        if (Decode(bytes) != text) throw new InvalidDataException("Unable to preserve the UI file encoding.");
        return bytes;
    }
    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length is <= 0 or > MaximumIniBytes) throw new InvalidDataException("Unsupported UI file size.");
        string text;
        try
        {
            if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) text = new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
            else if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) text = new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) text = new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
            else
            {
                try { text = new UTF8Encoding(false, true).GetString(bytes); }
                catch (DecoderFallbackException)
                {
                    // Windows-1252 keeps ASCII INI syntax and maps punctuation
                    // in 0x80..0x9f. The original bytes are always stored intact.
                    const string cp1252 = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";
                    var characters = Encoding.Latin1.GetChars(bytes);
                    for (int i = 0; i < characters.Length; i++)
                        if (characters[i] is >= '\u0080' and <= '\u009f') characters[i] = cp1252[characters[i] - '\u0080'];
                    text = new string(characters);
                }
            }
        }
        catch (DecoderFallbackException error) { throw new InvalidDataException("The UI file has invalid text encoding.", error); }
        if (text.Contains('\0')) throw new InvalidDataException("The UI file contains binary or unsupported text data.");
        return text;
    }
}
