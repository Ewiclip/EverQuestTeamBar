using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TeamBar;

// EQ's Copy Layout picker uses UI_name_server[_CLASS].ini. Keep the profile
// label in the first field. Automated chat entry still uses only GUID staging
// files, so the user-supplied label never becomes part of a command.
internal static class EqUiNamedCopy
{
    private const int MaximumVersion = 9999;
    private const int MaximumLabel = 44;
    private static readonly Regex GeneratedName = new(
        @"\AUI_TeamBar[A-Za-z0-9]{1,44}V([1-9][0-9]{0,3})_[A-Za-z][A-Za-z0-9]{0,63}(?:_[A-Za-z]{3})?\.ini\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static bool IsGenerated(string fileName) => GeneratedName.IsMatch(fileName ?? "");

    internal static bool Matches(string fileName, string name, EqUiSourceIdentity identity)
    {
        var match = GeneratedName.Match(fileName ?? "");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int version) &&
            string.Equals(fileName, FileName(name, identity, version), StringComparison.OrdinalIgnoreCase);
    }

    internal static string FileName(string name, EqUiSourceIdentity identity, int version = 1)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 || name.Any(char.IsControl))
            throw new InvalidDataException("Enter a layout name of up to 100 characters without control characters.");
        if (version is < 1 or > MaximumVersion || EqUiProfileStore.Identify(identity.FileName) != identity ||
            IsGenerated(identity.FileName))
            throw new InvalidDataException("Choose the original EQ character file to create a named layout.");

        // Whitespace and punctuation separate words without introducing filename
        // delimiters. Preserve the full, unmodified display name in Team Bar.
        string clean = name.Trim();
        var label = new StringBuilder();
        bool start = true;
        foreach (char c in clean.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (!char.IsAsciiLetterOrDigit(c)) { start = true; continue; }
            label.Append(start ? char.ToUpperInvariant(c) : c);
            start = false;
        }
        string slug = label.ToString();
        string alias = slug.StartsWith(identity.Character, StringComparison.OrdinalIgnoreCase)
            ? slug : identity.Character + slug;
        if (slug.Length == 0 || alias.Length > MaximumLabel)
        {
            // Keep non-Latin labels and names with a common long prefix distinct.
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.Character + "|" + clean)), 0, 4);
            alias = alias[..Math.Min(alias.Length, MaximumLabel - digest.Length)] + digest;
        }
        string persona = identity.Persona is null ? "" : "_" + identity.Persona;
        return $"UI_TeamBar{alias}V{version.ToString(CultureInfo.InvariantCulture)}_{identity.Server}{persona}.ini";
    }

    // The store verifies the Live installation and immutable bytes before
    // publishing. Only explicitly named saves should create a picker entry.
    internal static string Publish(EqUiProfileMetadata metadata, byte[] bytes)
    {
        var identity = EqUiProfileStore.Identify(metadata.SourceFileName);
        if (metadata.Character != identity.Character || metadata.Server != identity.Server || metadata.Persona != identity.Persona ||
            !EqIconInstallation.IsLocalPath(metadata.Installation))
            throw new InvalidDataException("The character, server, persona or EQ folder no longer matches this layout.");
        if (bytes.Length is <= 0 or > EqUiProfileStore.MaximumIniBytes ||
            !Convert.ToHexString(SHA256.HashData(bytes)).Equals(metadata.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The named EQ copy does not match the saved layout. Refresh the preview and save again.");
        string directory = ProfileMigration.SafeFullPath(metadata.Installation);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("The EQ folder is unavailable. Check the installation and refresh the preview.");
        string candidate = FileName(metadata.Name, identity);
        string temporary = ProfileMigration.SafeFullPath(Path.Combine(directory, $".team-bar-{Guid.NewGuid():N}.tmp"));
        bool created = false;
        try
        {
            // Finish the file before it can be enumerated as a UI layout. Each
            // retry uses a no-overwrite rename, including racing saves.
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            for (int version = 1; version <= MaximumVersion; version++)
            {
                if (version > 1) candidate = FileName(metadata.Name, identity, version);
                string destination = ProfileMigration.SafeFullPath(Path.Combine(directory, candidate));
                if (File.Exists(destination) || Directory.Exists(destination)) continue;
                try { File.Move(temporary, destination, overwrite: false); }
                catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { continue; }
                created = false;
                return candidate;
            }
            throw new IOException("All versions of this EQ layout name are in use. Choose another layout name.");
        }
        finally
        {
            if (created) File.Delete(ProfileMigration.SafeFullPath(temporary));
        }
    }
}
