using System.Runtime.InteropServices;

namespace TeamBar;

internal static class EqDesktopShortcutTests
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string fixture = Directory.CreateDirectory(Path.Combine(root, "shortcuts")).FullName;
        string desktop = Directory.CreateDirectory(Path.Combine(fixture, "Desktop")).FullName;
        string publicDesktop = Directory.CreateDirectory(Path.Combine(fixture, "Shared Desktop")).FullName;
        string live = Installation(fixture, "Installation A", "live");
        string beta = Installation(fixture, "Installation B", "beta");
        string another = Installation(fixture, "Installation C", "live");
        string launcher = Path.Combine(live, "LaunchPad.exe");
        string primary = Link(desktop, "EverQuest", launcher, beta);
        string betaShortcut = Link(publicDesktop, "My characters", Path.Combine(beta, "eqgame.exe"), live);
        var resolved = EqDesktopShortcuts.FromShortcut(primary);
        check(resolved.Directory == live && resolved.Channel == "Live", "The desktop shortcut target identifies its Live installation despite a different working directory.");
        check(rejects(betaShortcut), "A Beta target is rejected even when the shortcut's working directory is Live.");
        check(EqDesktopShortcuts.FindOnDesktops([publicDesktop]) is null, "A desktop with only a Beta installation offers no offline installation.");
        string stale = Link(publicDesktop, "Old game", Path.Combine(fixture, "Removed", "eqgame.exe"), live);
        string otherApp = Path.Combine(live, "unrelated.exe");
        File.WriteAllBytes(otherApp, []);
        string unrelated = Link(desktop, "Non-game", otherApp, live);
        Link(publicDesktop, "Another shortcut to the same Live game", Path.Combine(live, "eqgame.exe"), beta);
        check(EqDesktopShortcuts.FindOnDesktops([desktop, publicDesktop])?.Directory == live, "Automatic discovery deduplicates both desktops, ignores stale and unrelated targets, and prefers the single Live install.");
        bool rejects(string link)
        {
            try { EqDesktopShortcuts.FromShortcut(link); return false; }
            catch (InvalidDataException) { return true; }
        }
        check(rejects(stale) && rejects(unrelated), "A stale or unrelated launcher shortcut cannot be saved as the game installation.");
        Link(desktop, "Other Live game", Path.Combine(another, "LaunchPad.exe"), live);
        check(EqDesktopShortcuts.FindOnDesktops([desktop, publicDesktop]) is null, "Two distinct Live installations leave the offline installation unselected.");
        var store = new LocalUserSettingsStore(Path.Combine(fixture, "settings.json"));
        store.SaveScreenDirectory(live);
        store.SaveEqShortcut(primary);
        try { store.SaveEqShortcut(betaShortcut); }
        catch (InvalidDataException) { }
        check(store.Load().EqShortcut == primary && store.Load().ScreenGameDirectory == live,
            "Choosing a Beta shortcut preserves the saved Live shortcut and layout preference.");
        check(EqDesktopShortcuts.Offline(store.Load() with { EqShortcut = betaShortcut })?.Directory == live,
            "An existing preference for a Beta shortcut falls back to the saved Live layout folder.");
        Link(desktop, "EverQuest", Path.Combine(another, "eqgame.exe"), beta);
        check(EqDesktopShortcuts.Offline(store.Load())?.Directory == another, "An edited Live shortcut is re-resolved rather than trusting a saved folder.");
    }

    private static string Installation(string root, string name, string channel)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "LaunchPad.exe"), []);
        File.WriteAllBytes(Path.Combine(folder, "eqgame.exe"), []);
        File.WriteAllText(Path.Combine(folder, "LaunchPad.ini"), $"[Settings]\nid=eq\nappName=EverQuest\nenvironment={channel}\n");
        return folder;
    }

    private static string Link(string folder, string name, string target, string workingDirectory)
    {
        string path = Path.Combine(folder, name + ".lnk");
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        object? shortcut = null;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(path);
            ((dynamic)shortcut).TargetPath = target;
            ((dynamic)shortcut).WorkingDirectory = workingDirectory;
            ((dynamic)shortcut).Arguments = "patchme";
            ((dynamic)shortcut).Save();
            return path;
        }
        finally
        {
            if (shortcut is not null) Marshal.ReleaseComObject(shortcut);
            Marshal.ReleaseComObject(shell);
        }
    }
}
