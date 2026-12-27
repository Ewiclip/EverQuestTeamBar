using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace TeamBar;

internal enum DisplayAction { Inspect, Refresh, Reset, Save, Restore }

internal readonly record struct DisplaySession(int Pid, long Started, nint Window)
{
    internal static DisplaySession From(DetectedClient c) => new(c.ProcessId, c.StartedUtcTicks, (nint)c.Window);
}

internal sealed record DisplaySize(Size Client, bool Maximized, uint MonitorDpi, uint WindowDpi, Size WorkArea)
{
    internal string Label => $"{Client.Width} × {Client.Height}" + (Maximized ? " · Maximized" : "");
    private static string Scale(uint dpi) => dpi == 0 ? "unknown" : $"{dpi * 100d / 96:F0}%";
    internal string Scaling => $"Monitor {Scale(MonitorDpi)}  ·  EQ window {Scale(WindowDpi)}";
    internal bool SameScale(DisplaySize other) => MonitorDpi == other.MonitorDpi && WindowDpi == other.WindowDpi;
    internal static DisplaySize Read(nint h, Size client, bool maximized)
    {
        uint dpi = GetDpiForMonitor(MonitorFromWindow(h, 2), 0, out uint x, out _) == 0 ? x : 0;
        return new(client, maximized, dpi, GetDpiForWindow(h), Screen.FromHandle(h).WorkingArea.Size);
    }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}

// Session-only. Never apply a previous login's dimensions to a new process or HWND.
internal sealed class DisplayCheckpoints
{
    private readonly Dictionary<DisplaySession, (DisplaySize Size, bool Manual)> saved = new();

    internal DisplaySize? Find(DisplaySession session)
    {
        lock (saved) return saved.TryGetValue(session, out var item) ? item.Size : null;
    }

    internal void Remember(DisplaySession session, DisplaySize size, bool manual)
    {
        lock (saved)
        {
            if (!manual && saved.TryGetValue(session, out var prior) && prior.Manual) return;
            foreach (var stale in saved.Keys.Where(k => k.Pid == session.Pid || k.Window == session.Window).ToArray())
                saved.Remove(stale);
            if (saved.Count >= 128) saved.Remove(saved.Keys.First());
            saved[session] = (size, manual);
        }
    }
}

internal sealed record DisplayReport(DisplaySize Current, DisplaySize? Saved, string Overrides, string? SizeBlock, string Result)
{
    internal string? RestoreBlock => SizeBlock ?? (Saved == null ? "No saved resolution for this session." :
        !Current.SameScale(Saved) ? "The scale has changed. Return to the original display scale first." :
        Saved.Maximized && Current.WorkArea != Saved.WorkArea ? "Return to the original monitor work area first." :
        Current.Maximized && !Saved.Maximized ? "Choose Restore Down on the EQ window first." : null);
}

internal static class DisplayRepair
{
    internal static readonly DisplayCheckpoints Checkpoints = new();

    internal static DisplayReport Run(DetectedClient client, DisplayAction action, bool layoutActive)
    {
        var session = DisplaySession.From(client);
        var current = ClientSessions.ReadScreenWindow(session.Pid);
        if (current.Window != client.Window || current.StartedUtcTicks != session.Started ||
            current.Installation is not { Channel: "Live" } install || client.ClientChannel != "Live" ||
            !string.Equals(install.Executable, client.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The EQ session changed. Refresh the character list.");
        string launcher = Path.Combine(install.Directory, "LaunchPad.exe");
        string overrides = $"DPI overrides   ·   EQ: {Override(install.Executable)}   ·   LaunchPad: " +
            (File.Exists(launcher) ? Override(launcher) : "not found in this folder");
        return GameViewPlacements.RepairDisplay(session, action, layoutActive, Checkpoints, overrides);
    }

    // Compatibility flags are per executable. Inspect both scopes without modifying either.
    private static string Override(string file)
    {
        const string layers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey(layers);
            using var machine = Registry.LocalMachine.OpenSubKey(layers);
            return DescribeFlags($"{user?.GetValue(file)} {machine?.GetValue(file)}");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return "unavailable";
        }
    }

    internal static string DescribeFlags(string flags)
    {
        var tokens = flags.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool app = tokens.Contains("HIGHDPIAWARE"), system = tokens.Contains("DPIUNAWARE");
        if (app && system) return "conflicting settings";
        if (app) return "Application";
        if (system) return tokens.Contains("GDIDPISCALING") ? "System (Enhanced)" : "System";
        return "none detected";
    }
}

internal sealed partial class GameViewPlacements
{
    internal static DisplayReport RepairDisplay(DisplaySession session, DisplayAction action, bool layoutActive,
        DisplayCheckpoints checkpoints, string overrides)
    {
        var (pid, started, h) = session;
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        void Verify()
        {
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != started ||
                !GameViewWindows.Available(h, pid))
                throw new InvalidOperationException("Restore the same EQ window, close any dialogs and check again.");
        }
        DisplayReport Inspect(string message)
        {
            Verify();
            var current = DisplaySize.Read(h, ClientBounds(h, pid).Size, IsZoomed(h));
            string? block = layoutActive ? "End the active screen layout before saving or changing window sizes." :
                (ReadStyle(h, styleIndex) & caption) != caption ? "Switch EQ to windowed mode first." : null;
            return new(current, checkpoints.Find(session), overrides, block, message);
        }

        var report = Inspect("");
        if (action == DisplayAction.Inspect) return report;
        if (action == DisplayAction.Refresh)
            return GameViewWindows.RequestClientRedraw(h, pid) ? report with { Result = "Repaint requested." } :
                throw new InvalidOperationException("Windows could not request a repaint.");
        if (report.SizeBlock is string reason) throw new InvalidOperationException(reason);
        if (action == DisplayAction.Save)
        {
            checkpoints.Remember(session, report.Current, manual: true);
            return Inspect("Saved for this EQ window until EQ or Team Bar closes.");
        }
        if (!GameViewWindows.PreviewReceiverResponded(h, pid))
            throw new InvalidOperationException("EQ is busy. Wait for the window to respond and try again.");
        Verify();
        if (action == DisplayAction.Reset)
        {
            if (IsZoomed(h)) throw new InvalidOperationException("Choose Restore Down on the EQ window before resetting.");
            RefreshNormalResolution(h, pid);
        }
        else if (action == DisplayAction.Restore)
        {
            if (report.RestoreBlock is string blocked) throw new InvalidOperationException(blocked);
            var saved = report.Saved!;
            if (saved.Client == report.Current.Client && saved.Maximized == report.Current.Maximized)
                return report with { Result = "Already at the saved resolution." };
            var before = Bounds(h);
            var placement = ReadPlacement(h);
            try
            {
                if (saved.Maximized)
                {
                    if (!IsZoomed(h)) PreserveForeground(window => window == h, () => SendSystemCommand(h, pid, 0xF030));
                }
                else
                {
                    var size = before.Size - report.Current.Client + saved.Client;
                    var area = Screen.FromHandle(h).WorkingArea;
                    var frame = new Rectangle(before.Location, size);
                    frame.X = Math.Clamp(frame.X, area.Left, Math.Max(area.Left, area.Right - size.Width));
                    frame.Y = Math.Clamp(frame.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
                    WithResizeNotifications(h, pid, resized: true, restoring: false, () =>
                    {
                        Verify();
                        PositionOuter(h, "EQ", frame);
                    });
                }
                Verify();
                if (IsZoomed(h) != saved.Maximized || ClientBounds(h, pid).Size != saved.Client)
                    throw new InvalidOperationException("EQ did not keep the saved resolution.");
            }
            catch
            {
                if (!process.HasExited && GameViewWindows.Available(h, pid))
                    SetWindowPlacement(h, ref placement);
                throw;
            }
        }
        else throw new ArgumentOutOfRangeException(nameof(action));
        Verify();
        GameViewWindows.RequestClientRedraw(h, pid);
        return Inspect(action == DisplayAction.Reset ? "Window size reset. Check the game picture." : "Saved resolution restored.");
    }
}
