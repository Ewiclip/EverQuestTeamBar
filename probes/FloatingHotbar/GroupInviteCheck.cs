#if !TEAMBAR_PUBLIC_RELEASE
namespace TeamBar;

// Developer-only, launched manually. Never starts the sender or performs a
// group action. Report transitions to this console, never to a chat log.
internal static class GroupInviteCheck
{
    internal static int Run()
    {
        Console.WriteLine("Team Bar | Read-only group invite check");
        if (!GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection) || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
        {
            Console.WriteLine("Enable Screen Detection and Spell Bar Data in Team Bar before checking.");
            return 1;
        }
        var clients = Identity.Discover().Clients;
        if (clients.Length == 0) { Console.WriteLine("No supported Live character found."); return 1; }
        Console.WriteLine("Watching for 2 minutes. Send a manual invite to a solo character once they show no pending invite.");
        Console.WriteLine("Leave it pending for a few seconds, then decline it in EQ. This check sends no input.");
        var last = new Dictionary<int, string>();
        long until = Environment.TickCount64 + 120000;
        do
        {
            foreach (var c in clients)
            {
                string status;
                try
                {
                    var member = GroupTargetReader.CaptureMembership(c);
                    status = member.Invitation switch
                    {
                        null => "invitation status unavailable",
                        { Inviter: { } name } => "pending invite from " + name,
                        _ when member.Others.Length > 0 => "grouped",
                        _ => "no pending invite"
                    };
                }
                catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { status = "group reading unavailable"; }
                if (last.GetValueOrDefault(c.ProcessId) == status) continue;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {c.Character.Name}  -  {status}");
                last[c.ProcessId] = status;
            }
            Thread.Sleep(500);
        } while (Environment.TickCount64 < until);
        Console.WriteLine("Check finished.");
        return 0;
    }
}
#endif
