using System.Text.Json;
using W = System.Windows;

namespace TeamBar;

internal static class EqIconInstallation
{
    internal static string Directory
    {
        get
        {
            var settings = new UserSettings();
            try { settings = new LocalUserSettingsStore(LocalUserSettingsStore.DefaultPath).Load(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { /* Artwork is optional when preferences cannot be read. */ }
            if (HasUsableArtwork(settings.IconGameDirectory)) return settings.IconGameDirectory!;
            var active = ClientSessions.RunningInstallations();
            var running = active.OrderBy(i => i.Directory, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(i => HasArtworkLayout(i.Directory));
            if (running is not null) return running.Directory;
            if (active.Length == 0 && EqDesktopShortcuts.Offline(settings) is { } offline && HasArtworkLayout(offline.Directory))
                return offline.Directory;
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var publicFiles = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
            var candidates = new[] { ScreenInstallation.Original, Path.Combine(programs, "Steam", "steamapps", "common", "EverQuest"),
                Path.Combine(publicFiles, "Daybreak Game Company", "Installed Games", "EverQuest") };
            return candidates.FirstOrDefault(HasUsableArtwork) ?? "";
        }
    }

    internal static bool IsLocalPath(string? path) => path is { Length: >= 3 } && char.IsAsciiLetter(path[0])
        && path[1] == ':' && path[2] is '\\' or '/' && Path.IsPathFullyQualified(path);

    internal static bool HasUsableArtwork(string? directory)
    {
        if (directory is null || !HasArtworkLayout(directory)) return false;
        // A standalone artwork folder only supplies icons and has no game channel.
        if (!File.Exists(Path.Combine(directory, "eqgame.exe")) && !File.Exists(Path.Combine(directory, "LaunchPad.ini")))
            return true;
        try { EqInstallationDiscovery.FromLiveDirectory(directory); return true; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private static bool HasArtworkLayout(string directory)
    {
        if (!IsLocalPath(directory)) return false;
        string folder = Path.Combine(directory, "uifiles", "default");
        return File.Exists(Path.Combine(folder, "EQUI_SpellIcons.xml")) || File.Exists(Path.Combine(folder, "EQUI_DragItems.xml"))
            || File.Exists(Path.Combine(folder, "EQUI_Animations.xml"));
    }

    internal static bool ChooseFolder(W.Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose your EverQuest Live artwork folder",
            InitialDirectory = EqIconArtwork.Shared.GameDirectory };
        if (dialog.ShowDialog(owner) != true) return false;
        string path = Path.GetFullPath(dialog.FolderName);
        if (!HasUsableArtwork(path)) throw new InvalidDataException("Choose an EverQuest Live installation or standalone artwork folder containing uifiles\\default.");
        new LocalUserSettingsStore(LocalUserSettingsStore.DefaultPath).SaveIconDirectory(path);
        EqIconArtwork.UseDirectory(path);
        return true;
    }
}
