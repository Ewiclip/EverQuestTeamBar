using TeamBar;

internal static class GameViewLaunchGuardTests
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string directory = Directory.CreateDirectory(Path.Combine(root, "launch-guard")).FullName;
        string install = Directory.CreateDirectory(Path.Combine(directory, "game")).FullName;
        string journal = Path.Combine(directory, "guard.json");
        string ini = Path.Combine(install, "eqclient.ini");
        File.WriteAllBytes(Path.Combine(install, "eqgame.exe"), []);

        var left = new GameViewLaunchPosition(3440, -31, 1704, 1440, 0);
        var right = left with { X = 5160 };
        var client = new Size(1704, 1440);
        var frame = new Rectangle(left.X, left.ParkedY, 1720, 1479);
        var neighbor = new Rectangle(right.X, right.ParkedY, 1720, 1479);
        const int firstPid = 8401, secondPid = 8402;
        long firstStart = DateTime.UtcNow.Ticks, secondStart = firstStart + 1;
        var running = new HashSet<(int, long)> { (firstPid, firstStart), (secondPid, secondStart) };
        GameViewLaunchGuard Restart() => new(journal, (pid, start) => running.Contains((pid, start)));
        static string Settings(int x, int y, string other = "unchanged") =>
            $"[Defaults]\r\nWindowedModeXOffset={x}\r\nWindowedModeYOffset={y}\r\nMaximized=0\r\n" +
            $"[VideoMode]\r\nWindowedWidth=1704\r\nWindowedHeight=1440\r\nFullscreen=0\r\n[Other]\r\nOption={other}\r\n";

        File.WriteAllText(ini, Settings(left.X, left.SafeY));
        var guard = Restart();
        guard.Record(ini, firstPid, firstStart, left);
        guard.Record(ini, secondPid, secondStart, right);
        guard = Restart();
        guard.Poll(force: true);
        check(guard.TryFind(ini, frame, client, out var safeLeft) && safeLeft == new Point(left.X, left.SafeY) &&
            guard.TryFind(ini, neighbor, client, out var safeRight) && safeRight == new Point(right.X, right.SafeY) &&
            !guard.TryFind(ini, neighbor, new Size(client.Width - 1, client.Height), out _),
            "Restarting Layout Lab retains both exact parked window signatures for a shared EQ installation.");

        var legitimate = Settings(left.X + 40, left.ParkedY, "edited by the player");
        File.WriteAllText(ini, legitimate);
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == legitimate, "A player's new launch placement and unrelated settings survive a layout scan.");

        File.WriteAllText(ini, Settings(right.X, right.ParkedY));
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == Settings(right.X, right.SafeY), "Either character's last write to a shared EQ INI can be repaired.");
        var writeTime = File.GetLastWriteTimeUtc(ini);
        guard.Poll(force: true); // Observe the clean file at the timestamp the game will reuse.
        File.WriteAllText(ini, Settings(right.X, right.ParkedY));
        File.SetLastWriteTimeUtc(ini, writeTime);
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == Settings(right.X, right.SafeY), "A forced scan also repairs a repeated game write with the same timestamp.");

        running.Remove((firstPid, firstStart));
        running.Add((firstPid, firstStart + 100)); // A different process now has this PID.
        File.WriteAllText(ini, Settings(left.X, left.ParkedY, "saved at exit"));
        using (File.Open(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            guard = Restart();
            guard.Poll(force: true);
            check(File.Exists(journal) && guard.TryFind(ini, frame, client, out _),
                "An INI held by its writer keeps the exited character's recovery record available for retry.");
        }
        guard = Restart();
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == Settings(left.X, left.SafeY, "saved at exit") &&
            !guard.TryFind(ini, frame, client, out _) && guard.TryFind(ini, neighbor, client, out _) && File.Exists(journal),
            "Recovery after a crash repairs the exited game's final write and releases its record even if its PID was reused.");

        running.Remove((secondPid, secondStart));
        File.WriteAllText(ini, Settings(right.X, right.ParkedY, "last game closed"));
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == Settings(right.X, right.SafeY, "last game closed") && !File.Exists(journal),
            "The last game closing leaves a reachable launch position and clears the completed recovery journal.");

        Rectangle[] displays = [new(-1920, 0, 1920, 1080), new(1280, -1080, 1920, 1080), new(0, -1080, 1280, 1080)];
        var work = new Rectangle(40, -1056, 1240, 1056);
        var renderer = new Rectangle(1 - client.Width, -1079 - client.Height, client.Width, client.Height);
        var outer = new Rectangle(renderer.Left - 8, renderer.Top - 31, frame.Width, frame.Height);
        var parked = GameViewPlacements.LaunchPosition(outer, renderer, work, displays)
            ?? throw new InvalidOperationException("No launch claim for a scaled renderer.");
        check(parked == new GameViewLaunchPosition(outer.Left, outer.Top, client.Width, client.Height, work.Top, work.Left),
            "A single client pixel at the upper-left display corner records both launch offsets.");
        var above = new Rectangle(0, -1080 - 64 - client.Height, client.Width, client.Height);
        check(GameViewPlacements.LaunchPosition(new Rectangle(-8, above.Top - 31, frame.Width, frame.Height),
                above, work, displays) is { SafeX: null, SafeY: -1056 },
            "Legacy fully parked windows keep their horizontal launch position.");
        running.Add((firstPid, firstStart));
        guard.Record(ini, firstPid, firstStart, parked);
        guard = Restart();
        check(guard.TryFind(ini, outer, client, out var recovered) && recovered == work.Location &&
            !guard.TryFind(ini, outer with { X = outer.X + 1 }, client, out _),
            "Live recovery recognizes only the exact saved scaled frame and client dimensions.");
        var normal = outer with { X = outer.X - 40, Y = outer.Y - 24 };
        var restored = GameViewPlacements.ReachableRestoreBounds(outer, normal, renderer, recovered.Y, displays, recovered.X);
        check(restored == (new Rectangle(work.Location, frame.Size), new Rectangle(displays[2].Location, frame.Size)),
            "Live recovery restores both axes and preserves the workspace offset for a renderer wider than the display.");
        var moved = Settings(outer.X + 1, outer.Y);
        File.WriteAllText(ini, moved);
        guard.Poll(force: true);
        check(File.ReadAllText(ini) == moved, "One pixel of manual movement invalidates the entire two-axis launch claim.");
        static string Reversed(int x, int y) => Settings(x, y, "café")
            .Replace($"WindowedModeXOffset={x}\r\nWindowedModeYOffset={y}", $"WindowedModeYOffset= {y}\r\nWindowedModeXOffset= {x}");
        var encoding = System.Text.Encoding.Unicode;
        File.WriteAllText(ini, Reversed(outer.X, outer.Y), encoding);
        var unchanged = File.ReadAllBytes(ini);
        EqLaunchPosition.Repair(ini, [parked, parked with { SafeX = work.Left + 1 }]);
        check(File.ReadAllBytes(ini).SequenceEqual(unchanged), "Ambiguous horizontal recovery also leaves the vertical offset unchanged.");
        running.Remove((firstPid, firstStart));
        guard.Poll(force: true);
        check(File.ReadAllBytes(ini).SequenceEqual(encoding.GetPreamble().Concat(encoding.GetBytes(Reversed(work.Left, work.Top)))) &&
            !File.Exists(journal), "Logout repairs both offsets in either order and preserves UTF-16, whitespace and other settings.");

        File.WriteAllText(Path.Combine(install, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
        string secondInstall = Directory.CreateDirectory(Path.Combine(directory, "other game")).FullName;
        File.Copy(Path.Combine(install, "LaunchPad.ini"), Path.Combine(secondInstall, "LaunchPad.ini"));
        File.WriteAllBytes(Path.Combine(secondInstall, "eqgame.exe"), []);
        string secondIni = Path.Combine(secondInstall, "eqclient.ini");
        string firstJournal = Path.Combine(directory, ScreenInstallation.RecoveryName("game-view-launch-recovery", install));
        string secondJournal = Path.Combine(directory, ScreenInstallation.RecoveryName("game-view-launch-recovery", secondInstall));
        var firstGuard = new GameViewLaunchGuard(firstJournal, (_, _) => false, installationScoped: true);
        var secondGuard = new GameViewLaunchGuard(secondJournal, (_, _) => false, installationScoped: true);
        firstGuard.Record(ini, firstPid, firstStart, left);
        secondGuard.Record(secondIni, secondPid, secondStart, left with { SafeY = 20 });
        bool otherFolderRejected = false;
        try { firstGuard.Record(secondIni, secondPid, secondStart, left); }
        catch (InvalidDataException) { otherFolderRejected = true; }
        check(otherFolderRejected, "Launch recovery rejects another running installation's INI even for an identical parked slot.");
        File.WriteAllText(Path.Combine(directory, "game-view-launch-recovery-backup.json"), "untouched");
        check(ScreenInstallation.RecoveryFiles(directory, "game-view-launch-recovery").ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals([firstJournal, secondJournal]), "Restart locates both installation journals and skips backup files.");
        File.WriteAllText(ini, Settings(left.X, left.ParkedY));
        File.WriteAllText(secondIni, Settings(left.X, left.ParkedY));
        firstGuard.Poll(force: true);
        check(File.ReadAllText(ini) == Settings(left.X, left.SafeY) && File.ReadAllText(secondIni) == Settings(left.X, left.ParkedY),
            "Restoring the first installation leaves the second installation's launch settings alone.");
        secondGuard.Poll(force: true);
        check(File.ReadAllText(secondIni) == Settings(left.X, 20) && !File.Exists(firstJournal) && !File.Exists(secondJournal),
            "The second installation recovers its own saved position and removes only its own completed journal.");
    }
}
