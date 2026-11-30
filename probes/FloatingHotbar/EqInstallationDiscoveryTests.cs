namespace TeamBar;

internal static class EqInstallationDiscoveryTests
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string game = Directory.CreateDirectory(Path.Combine(root, "installation discovery", "Custom Game")).FullName;
        string executable = Path.Combine(game, "eqgame.exe");
        string ini = Path.Combine(game, "LaunchPad.ini");
        const string live = "[Settings]\nappName=EverQuest\nid=eq\n";

        static bool Rejected(string path)
        {
            try { EqInstallationDiscovery.FromExecutable(path); return false; }
            catch (InvalidDataException) { return true; }
        }

        File.WriteAllText(ini, live);
        check(Rejected(executable), "Missing eqgame.exe cannot identify an installation.");
        File.WriteAllBytes(executable, []);
        var found = EqInstallationDiscovery.FromExecutable(Path.Combine(game, ".", "eqgame.exe"));
        check(found == new EqInstallation(game, executable, "Live"),
            "The running game's normalized location identifies Live on a custom installation path.");
        Directory.CreateDirectory(Path.Combine(game, "uifiles", "default"));
        File.WriteAllText(Path.Combine(game, "uifiles", "default", "EQUI_SpellIcons.xml"), "<XML/>");
        check(EqIconInstallation.HasUsableArtwork(game), "A custom Live installation can provide artwork.");

        File.WriteAllText(ini, "[Other]\nenvironment=test\n[settings]\n appNAME = EverQuest\nID=EQ\n Environment = BeTa\n");
        check(EqInstallationDiscovery.FromExecutable(executable).Channel == "Beta",
            "Beta is detected from the current launcher's Settings even when the same folder was previously Live.");
        check(!EqIconInstallation.HasUsableArtwork(game), "An artwork folder switched to Beta is excluded even if its artwork still exists.");

        File.WriteAllText(ini, live + "environment=LIVE\n");
        check(EqInstallationDiscovery.FromExecutable(executable).Channel == "Live",
            "The launcher can explicitly identify Live.");
        File.WriteAllText(ini, live + "environment=TEST\n");
        check(Rejected(executable), "Test is excluded without falling back to Live.");
        File.WriteAllText(ini, "[Settings]\nid=eqns\nappName=EverQuest Legends\n");
        check(Rejected(executable), "Another game using the same executable name is excluded.");
        File.WriteAllText(ini, "[Other]\nid=eq\n[Settings]\nappName=EverQuest\n");
        check(Rejected(executable), "Missing game identity in Settings cannot be inferred from another section.");
        File.WriteAllText(ini, live + "Environment=live\nENVIRONMENT=beta\n");
        check(Rejected(executable), "Duplicate channel keys cannot identify two channels for one client.");
        File.WriteAllText(ini, live + "environment beta\n");
        check(Rejected(executable), "A malformed channel setting cannot silently classify a client as Live.");
        File.WriteAllText(ini, new string('X', 65537));
        check(Rejected(executable), "Oversized launcher metadata is excluded.");
        File.Delete(ini);
        check(Rejected(executable), "An executable alone does not identify its EverQuest channel.");
        check(Rejected("eqgame.exe") && Rejected(@"\\server\share\eqgame.exe") && Rejected(Path.Combine(game, "other.exe")),
            "Discovery requires a local absolute eqgame.exe path.");
        File.Delete(executable);
        check(EqIconInstallation.HasUsableArtwork(game), "A standalone artwork directory continues to provide icons without an installation.");
    }
}
