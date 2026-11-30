namespace TeamBar;

internal sealed record EqInstallation(string Directory, string Executable, string Channel);

internal static class EqInstallationDiscovery
{
    internal static EqInstallation FromLiveDirectory(string directory)
    {
        var installation = FromExecutable(Path.Combine(directory, "eqgame.exe"));
        if (installation.Channel != "Live") throw new InvalidDataException("Choose an EverQuest Live installation.");
        return installation;
    }

    internal static EqInstallation FromExecutable(string path)
    {
        if (!EqIconInstallation.IsLocalPath(path) ||
            !string.Equals(Path.GetFileName(path), "eqgame.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an EverQuest installation with eqgame.exe on a local drive.");

        string executable = Path.GetFullPath(path);
        if (new DriveInfo(Path.GetPathRoot(executable)!).DriveType == DriveType.Network)
            throw new InvalidDataException("Choose an EverQuest installation on a local drive.");
        if (!File.Exists(executable))
            throw new InvalidDataException("The EverQuest installation is missing eqgame.exe.");

        string directory = Path.GetDirectoryName(executable)!;
        string launcher = Path.Combine(directory, "LaunchPad.ini");
        if (!File.Exists(launcher))
            throw new InvalidDataException("The game folder needs LaunchPad.ini to identify its EverQuest channel.");
        // Read a fresh snapshot. A launcher can switch channels without replacing
        // the executable, and several game processes can share this installation.
        using var stream = File.OpenRead(launcher);
        if (stream.Length > 65536)
            throw new InvalidDataException("LaunchPad.ini is too large to identify the EverQuest channel.");
        using var reader = new StreamReader(stream);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool inSettings = false;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                if (line[^1] != ']') throw new InvalidDataException("LaunchPad.ini contains a malformed section.");
                inSettings = line.Equals("[Settings]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inSettings) continue;
            int separator = line.IndexOf('=');
            if (separator <= 0 || line.Contains('\0'))
                throw new InvalidDataException("LaunchPad.ini contains a malformed setting.");
            string key = line[..separator].Trim();
            if (!key.Equals("id", StringComparison.OrdinalIgnoreCase) && !key.Equals("appName", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("environment", StringComparison.OrdinalIgnoreCase)) continue;
            if (!fields.TryAdd(key, line[(separator + 1)..].Trim()))
                throw new InvalidDataException("LaunchPad.ini contains duplicate game or channel settings.");
        }

        if (!string.Equals(fields.GetValueOrDefault("id"), "eq", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(fields.GetValueOrDefault("appName"), "EverQuest", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The launcher settings do not identify an EverQuest installation.");
        string environment = fields.GetValueOrDefault("environment", "live");
        if (environment.Equals("live", StringComparison.OrdinalIgnoreCase)) return new(directory, executable, "Live");
        if (environment.Equals("beta", StringComparison.OrdinalIgnoreCase)) return new(directory, executable, "Beta");
        throw new InvalidDataException("Team Bar requires an EverQuest Live installation.");
    }
}
