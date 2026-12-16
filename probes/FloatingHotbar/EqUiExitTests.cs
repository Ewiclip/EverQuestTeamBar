namespace TeamBar;

// Exercise the restore projection without creating a game window, changing the
// desktop, or starting a chat transport.
internal static class EqUiExitTests
{
    internal static void Run()
    {
        const string id = "0123456789abcdef0123456789abcdef";
        var metadata = new EqUiProfileMetadata(1, id, "Example", "Caster", "Example", "SHM", "Example", "dark",
            "UI_Caster_Example_SHM.ini", new string('a', 64), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 3438, 1360)
            { Sync = new(3440, 1369, 3438, 1360) };
        var client = new DetectedClient(12, 34, 56, 0, new("Caster", 10, 130));
        var placements = new GameViewPlacements(persist: false);
        placements.AddUiExitFixture(client, maximized: true, new Size(3440, 1369));
        var original = placements.OriginalUiState(client);
        if (TeamBarApplication.ExitUiDestination(metadata, original) != new EqUiLayoutBinding(id, "3440x1369", 3440, 1369))
            throw new InvalidOperationException("An original maximum must use its reviewed client size, not the current slot or outer frame.");
        if (placements.OriginalUiState(client with { ProcessId = 13 }) is not null ||
            placements.OriginalUiState(client with { Window = 57 }) is not null ||
            placements.OriginalUiState(client with { StartedUtcTicks = 35 }) is not null)
            throw new InvalidOperationException("A different game session must not inherit the prior UI destination.");
        var windowed = client with { Window = 17 };
        placements.AddUiExitFixture(windowed, maximized: false, new Size(3438, 1360));
        if (TeamBarApplication.ExitUiDestination(metadata, placements.OriginalUiState(windowed)) !=
            new EqUiLayoutBinding(id, "Windowed", 3438, 1360))
            throw new InvalidOperationException("Returning to a restored window must select Windowed.");
        var equal = metadata with { Sync = new(3440, 1369, 3440, 1369) };
        if (TeamBarApplication.ExitUiDestination(equal, (false, new Size(3440, 1369))).LayoutKey != "Windowed" ||
            TeamBarApplication.ExitUiDestination(equal, original).LayoutKey != "3440x1369")
            throw new InvalidOperationException("Mode must distinguish two reviewed layouts with the same dimensions.");
        Reject(() => TeamBarApplication.ExitUiDestination(metadata with { Sync = null }, original));
        Reject(() => TeamBarApplication.ExitUiDestination(metadata, null));
        if (TeamBarApplication.ExitUiDestination(metadata, (true, new Size(3440, 1368))).LayoutKey != "3440x1369")
            throw new InvalidOperationException("A one-pixel variation must retain the reviewed source key.");
        Reject(() => TeamBarApplication.ExitUiDestination(metadata, (true, new Size(3440, 1367))));
        Reject(() => TeamBarApplication.ExitUiDestination(metadata, (false, new Size(3440, 1369))));

        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("An unreviewed or unassigned destination must never load an EQ UI on exit.");
        }
    }
}

internal sealed partial class GameViewPlacements
{
    internal void AddUiExitFixture(DetectedClient client, bool maximized, Size size) =>
        entries.Add(new(client.ProcessId, client.StartedUtcTicks, client.Window, new Rectangle(-8, -8, 3456, 1408),
            new Rectangle(0, 0, 3440, 1392), new("Fixture", maximized, 0, 0, 1720, 1392), Point.Empty,
            OriginalClientSize: size));
}
