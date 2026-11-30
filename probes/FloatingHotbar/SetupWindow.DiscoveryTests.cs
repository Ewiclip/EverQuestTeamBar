using W = System.Windows;

namespace TeamBar;

public partial class SetupWindow
{
    internal static void RunDiscoveryTest(string output)
    {
        string root = Path.GetFullPath(output) + ".fixtures";
        if (File.Exists(output) || Directory.Exists(root)) throw new IOException("Use a fresh roster test output.");
        Directory.CreateDirectory(root);
        using var access = GameDataAccess.FixtureScope(true);
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new W.Threading.DispatcherSynchronizationContext(app.Dispatcher));
        string profile = Path.Combine(root, "team.json");
        var team = new TeamDefinition(1, [new("ranger", "Rowan")], [new("ranger-persona", "ranger", "Ranger")], []);
        TeamEditing.Save(profile, team, []);
        StandaloneButtons.Save(StandaloneButtons.PathFor(profile, "assist"), new(1, "assist", "Assist", team.Characters, team.Personas,
            [new(new(CharacterId: "ranger"), "H")], []), null);

        GameSession Window(string folder, string channel, int pid)
        {
            string directory = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            string executable = Path.Combine(directory, "eqgame.exe");
            File.WriteAllBytes(executable, []);
            File.WriteAllText(Path.Combine(directory, "LaunchPad.ini"), $"[Settings]\nid=eq\nappName=EverQuest\nenvironment={channel}\n");
            return new(pid, pid * 3, pid * 9, 0, "Fixture window") { Installation = EqInstallationDiscovery.FromExecutable(executable) };
        }
        var live = Window("Portable A", "live", 311);
        var beta = Window("Portable B", "beta", 312);
        var store = new LocalUserSettingsStore(Path.Combine(root, "settings.json"));
        store.SaveScreenDirectory(live.Installation!.Directory);
        GameSession[] running = [];
        int scans = 0;
        Discovery Discover()
        {
            Interlocked.Increment(ref scans);
            return new(ClientSessions.LiveWindows(Volatile.Read(ref running)).Select(w => new DetectedClient(w.ProcessId,
                w.StartedUtcTicks, w.Window, w.Left, new("Rowan", 4, 120)) { ExecutablePath = w.Installation!.Executable }).ToArray(), []);
        }
        var setup = new SetupWindow(profile, Path.Combine(root, "absent-controller.exe"), Discover, userSettings: store,
            windowProvider: () => Volatile.Read(ref running), requiresWindowedMode: _ => false)
        { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        var checks = new List<string>();
        void Await(Func<bool> condition, string message)
        {
            long deadline = Environment.TickCount64 + 10000;
            while (!condition() && Environment.TickCount64 < deadline) { setup.Settle(); Thread.Sleep(15); }
            if (!condition()) throw new InvalidOperationException($"{message} Status: {setup.StatusText.Text}. Roster: {setup.TeamCount.Text}. Files: {setup.ScreenFolderPath.Text}.");
            checks.Add(message);
        }
        try
        {
            setup.Show();
            setup.ScreensTab.IsChecked = true;
            Await(() => Volatile.Read(ref scans) > 0 && !setup.refreshing && setup.clients.Count == 0 &&
                setup.ChooseEqShortcut.IsVisible && setup.ScreenFolderPath.Text == "Waiting for EverQuest Live",
                "Opening Settings before the game shows an empty roster and the optional shortcut fallback.");
            Volatile.Write(ref running, [live, beta]);
            Await(() => !setup.refreshing && setup.clients.Count == 1 && !setup.TeamCount.Text.Contains("Beta") &&
                setup.ScreenFolderPath.Text == $"Live · {live.Installation!.Directory}" && !setup.ChooseEqShortcut.IsVisible,
                "The Settings timer picks up a new Live character and installation while ignoring the open Beta client.");
            var observed = setup.clients.Single();
            observed.Included = true;
            Await(() => observed.CanConnect && setup.SelectedClients().SingleOrDefault() == observed.Client && setup.ApplyControl.IsEnabled,
                "A detected custom-folder Live character can be selected and connected as a native hotkey recipient.");
            Volatile.Write(ref running, [beta]);
            Await(() => !setup.refreshing && setup.clients.Count == 0 && !setup.TeamCount.Text.Contains("Beta") &&
                setup.ScreenFolderPath.Text == "Waiting for EverQuest Live" && setup.ChooseEqShortcut.IsVisible &&
                setup.ScreenFolderNotice.Text == $"Offline files · Live · {live.Installation!.Directory}",
                "Closing Live restores its offline file settings even while Beta is running.");
        }
        finally { setup.CloseForExit(); }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
