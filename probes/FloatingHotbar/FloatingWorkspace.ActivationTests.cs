using TeamBar;

// Only the foreground process may change the foreground window, so a test running
// in the background cannot see a bar take focus that way. Activation still moves
// this thread's active window: hold one of our own windows active and check that
// it stays active.
internal sealed class ActiveWindowWatch : IDisposable
{
    private readonly Form holder = new()
    {
        Text = "Team Bar · Activation test", FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
        StartPosition = FormStartPosition.Manual, Bounds = new(-32000, -32000, 1, 1)
    };

    internal ActiveWindowWatch()
    {
        holder.Show(); Native.SetActiveWindow(holder.Handle); Application.DoEvents();
        if (Native.GetActiveWindow() != holder.Handle) throw new InvalidOperationException("The activation test could not hold its own window active.");
    }

    internal bool Kept { get { Application.DoEvents(); return Native.GetActiveWindow() == holder.Handle; } }

    public void Dispose() => holder.Dispose();
}

internal sealed partial class FloatingWorkspace
{
    internal static void TestOverlayBandKeepsFocus(string profile)
    {
        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        var team = new TeamDefinition(1, [new("runa", "Runa")], [new("runa-sk", "runa", "Shadowknight")], []);
        DetectedClient[] clients = [new(11, 1, 111, 0, new("Runa", 5, 130))];
        using var journal = new StreamWriter(Stream.Null);
        using var watch = new ActiveWindowWatch();
        using var workspace = new FloatingWorkspace(new("unused-controller", team, TeamEditing.Bind(team, clients), clients), [], profile, journal);
        workspace.Show();
        Check(watch.Kept && GameViewStacking.IsTopmost(workspace.Handle), "Floating buttons must open in the topmost band without taking focus.");
        workspace.SetOverlayTopmost(false);
        Check(watch.Kept && !GameViewStacking.IsTopmost(workspace.Handle), "Unpinning floating buttons must not activate them.");
        workspace.SetOverlayTopmost(true);
        Check(watch.Kept && GameViewStacking.IsTopmost(workspace.Handle),
            "Repinning floating buttons must not activate them: activation closes open menus such as the tray menu.");
        workspace.Close();
    }
}
