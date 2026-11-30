using System.Security.Cryptography;
using System.Text;

namespace TeamBar;

internal static class ScreenInstallation
{
    // Existing recovery filenames and the legacy preview-input capability use this path.
    internal const string Original = @"C:\EverQuest-Live";
    internal static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    internal static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static string Validate(string path)
    {
        if (!EqIconInstallation.IsLocalPath(path))
            throw new InvalidDataException("Choose an EverQuest Live installation on a local drive.");
        return EqInstallationDiscovery.FromLiveDirectory(path).Directory;
    }

    internal static string RecoveryName(string name, string folder)
    {
        if (Same(folder, Original)) return name + ".json";
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(folder).ToUpperInvariant()));
        return name + "-" + Convert.ToHexString(key.AsSpan(0, 16)) + ".json";
    }

    internal static IEnumerable<string> RecoveryFiles(string directory, string name)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, name + "*.json").Where(path =>
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            return stem.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                (stem.Length == name.Length + 33 && stem[name.Length] == '-' && stem[(name.Length + 1)..].All(char.IsAsciiHexDigit));
        });
    }
}
