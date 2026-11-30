using System.Runtime.InteropServices;

namespace TeamBar;

internal static class EqDesktopShortcuts
{
    internal static EqInstallation FromShortcut(string path)
    {
        if (!EqIconInstallation.IsLocalPath(path) || !Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            !IsLocalDrive(path) || !File.Exists(path))
            throw new InvalidDataException("Choose an existing EverQuest shortcut (.lnk) on a local drive.");
        string target = ReadTarget(Path.GetFullPath(path));
        if (!EqIconInstallation.IsLocalPath(target))
            throw new InvalidDataException("Choose a shortcut that points to a local EverQuest installation.");
        string name = Path.GetFileName(target);
        if (!name.Equals("LaunchPad.exe", StringComparison.OrdinalIgnoreCase) && !name.Equals("eqgame.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an EverQuest shortcut that opens LaunchPad.exe or eqgame.exe.");
        if (!IsLocalDrive(target) || !File.Exists(target))
            throw new InvalidDataException("The shortcut’s target is missing or is on a network drive.");
        return EqInstallationDiscovery.FromLiveDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
    }

    private static bool IsLocalDrive(string path) => new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Network;

    // Reading TargetPath does not open the target, interpret its arguments or use the shortcut's working directory.
    private static string ReadTarget(string path)
    {
        object? shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            shortcut = ((dynamic)shell).CreateShortcut(path);
            string? target = ((dynamic)shortcut).TargetPath;
            return Environment.ExpandEnvironmentVariables(target ?? "");
        }
        catch (COMException ex) { throw new InvalidDataException("Windows could not read that shortcut.", ex); }
        finally
        {
            if (shortcut is not null) Marshal.ReleaseComObject(shortcut);
            if (shell is not null) Marshal.ReleaseComObject(shell);
        }
    }

    internal static EqInstallation? Offline(UserSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.EqShortcut))
        {
            try { return FromShortcut(settings.EqShortcut); }
            catch (Exception e) when (Unavailable(e)) { }
        }
        if (EqIconInstallation.IsLocalPath(settings.ScreenGameDirectory))
        {
            try { return EqInstallationDiscovery.FromLiveDirectory(settings.ScreenGameDirectory!); }
            catch (Exception e) when (Unavailable(e)) { }
        }
        return FindOnDesktops([Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)]);
    }

    internal static EqInstallation? FindOnDesktops(IEnumerable<string> desktops)
    {
        var installations = new Dictionary<string, EqInstallation>(StringComparer.OrdinalIgnoreCase);
        foreach (string desktop in desktops.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] links;
            try
            {
                if (!EqIconInstallation.IsLocalPath(desktop) || !IsLocalDrive(desktop)) continue;
                links = Directory.GetFiles(desktop, "*.lnk", SearchOption.TopDirectoryOnly);
            }
            catch (Exception e) when (Unavailable(e)) { continue; }
            foreach (string link in links)
            {
                EqInstallation candidate;
                try { candidate = FromShortcut(link); }
                catch (Exception e) when (Unavailable(e)) { continue; }
                installations.TryAdd(candidate.Directory, candidate);
            }
        }
        return installations.Count == 1 ? installations.Values.Single() : null;
    }

    private static bool Unavailable(Exception e) =>
        e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
