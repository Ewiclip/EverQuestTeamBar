using System.ComponentModel;

internal static class CollectorIdentity
{
    internal static DetectedClient Read(int pid)
    {
#if TEAMBAR_APPLICATION
        if (!TeamBar.GameDataAccess.IsEnabled(MemoryFeature.DataCollection)) throw new InvalidDataException(TeamBar.GameDataAccess.DisabledReason(MemoryFeature.DataCollection));
        return Identity.Read(ClientSessions.ReadWindow(pid), MemoryFeature.DataCollection);
#else
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        CollectorBuild.ForPath(process.MainModule?.FileName ?? throw new InvalidDataException("The client executable is unavailable."));
        return Identity.Read(pid, MemoryFeature.DataCollection);
#endif
    }
    internal static Discovery Discover()
    {
#if TEAMBAR_APPLICATION
        if (!TeamBar.GameDataAccess.IsEnabled(MemoryFeature.DataCollection)) return new([], []);
        var windows = ClientSessions.ListWindows().ToDictionary(window => window.ProcessId);
        return Discover(windows.Keys, pid => Identity.Read(windows[pid], MemoryFeature.DataCollection));
#else
        return Discover(Identity.ProcessIds(), Read);
#endif
    }
    internal static Discovery Discover(IEnumerable<int> processIds, Func<int, DetectedClient> read)
    {
        var found = new List<DetectedClient>(); var errors = new List<string>();
        foreach (int pid in processIds)
        {
            try
            {
                var client = read(pid);
                if (client.ClientChannel != "Live") continue;
                CollectorBuild.ForClient(client).Require(CollectorCapability.Identity);
                found.Add(client);
            }
            catch (Exception error) when (error is InvalidDataException or Win32Exception or InvalidOperationException or ArgumentException or IOException)
            { errors.Add($"Client PID {pid} unavailable: {error.Message}"); }
        }
        return new(found.OrderBy(c => c.Left).ToArray(), errors.ToArray());
    }
}
