using Microsoft.Win32;
using System.Text.Json;

namespace TeamBar;

// Registry values are keyed by executable path. All characters in a folder share one repair.
internal interface IDpiStore
{
    string[] BackupFolders();
    string? Read(string path, bool machine = false, bool backup = false);
    void Write(string path, string? value, bool backup = false);
}

internal sealed class WindowsDpiStore : IDpiStore
{
    private const string Layers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string Backups = @"Software\TeamBar\DisplayRepair\Backups";

    public string[] BackupFolders()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Backups);
        return key?.GetValueNames() ?? [];
    }

    public string? Read(string path, bool machine = false, bool backup = false)
    {
        using var key = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(backup ? Backups : Layers);
        var data = key?.GetValue(path, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (data == null) return null;
        if (data is not string text || key!.GetValueKind(path) != RegistryValueKind.String)
            throw new InvalidDataException("Unexpected Windows compatibility value type. Check the file’s Compatibility settings.");
        return text;
    }

    public void Write(string path, string? value, bool backup = false)
    {
        using var key = Registry.CurrentUser.CreateSubKey(backup ? Backups : Layers);
        if (value == null) key.DeleteValue(path, throwOnMissingValue: false);
        else key.SetValue(path, value, RegistryValueKind.String);
        if (backup) key.Flush();
    }
}

internal sealed record DpiEntry(string File, string? User, string? Machine)
{
    private static readonly HashSet<string> DpiFlags = new(StringComparer.OrdinalIgnoreCase)
        { "HIGHDPIAWARE", "DPIUNAWARE", "GDIDPISCALING" };
    private static string[] Tokens(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    internal static string DescribeFlags(string? flags)
    {
        var tokens = Tokens(flags).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool app = tokens.Contains("HIGHDPIAWARE"), system = tokens.Contains("DPIUNAWARE");
        bool enhanced = tokens.Contains("GDIDPISCALING");
        if (app && system || enhanced && !system) return "conflicting settings";
        if (app) return "Application";
        if (system) return enhanced ? "System (Enhanced)" : "System";
        return "none";
    }

    internal static string WindowsScaling(string? original)
    {
        if (DescribeFlags(original) == "System") return original!;
        var keep = Tokens(original).Where(token => !DpiFlags.Contains(token)).ToList();
        if (keep.Count == 0) keep.Add("~");
        keep.Add("DPIUNAWARE");
        return string.Join(" ", keep);
    }

    internal bool MachineConflict => DescribeFlags(Machine) is not ("none" or "System");
    public string Summary => $"{Path.GetFileName(File)}   ·   This user: {DescribeFlags(User)}   ·   All users: {DescribeFlags(Machine)}";
}

internal sealed record DpiBackup(string Folder, bool Launcher, string? GameFlags, string? LauncherFlags, long CreatedUtc)
{
    internal static DpiBackup Parse(string text, string folder)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<DpiBackup>(text);
            if (saved != null && saved.Folder == folder && saved.CreatedUtc > 0 &&
                JsonSerializer.Serialize(saved) == text) return saved;
        }
        catch (JsonException) { }
        throw new InvalidDataException("The DPI backup could not be verified. No settings were changed.");
    }
}

internal sealed record DpiPlan(string Folder, DpiEntry Game, DpiEntry? Launcher, DpiBackup? Backup)
{
    internal IEnumerable<DpiEntry> Files => Launcher == null ? [Game] : [Game, Launcher];
    internal string? Original(DpiEntry entry) => entry == Game ? Backup!.GameFlags : Backup!.LauncherFlags;
    internal bool Conflict => Backup != null && Files.Any(f => f.User != Original(f) && f.User != DpiEntry.WindowsScaling(Original(f)));
    internal bool CanRestore => Backup != null && !Conflict;
    internal bool CanRepair => Backup == null && !Files.Any(f => f.MachineConflict) &&
        Files.Any(f => f.User != DpiEntry.WindowsScaling(f.User));
    internal string Status => Conflict ? "Compatibility settings changed outside Team Bar. Restore is blocked to protect those changes." :
        Backup != null ? "Original settings backed up for this Windows user." :
        Files.Any(f => f.MachineConflict) ? "An all-users override conflicts with Windows scaling. Review it in file properties first." :
        CanRepair ? "" : "Windows scaling is already selected for this user.";
}

internal sealed class DpiRepair(IDpiStore store)
{
    private static readonly object Gate = new();
    internal string[] BackupFolders() => store.BackupFolders();

    internal DpiPlan Inspect(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || !EqIconInstallation.IsLocalPath(folder) ||
            !string.Equals(ScreenInstallation.Normalize(folder), folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid EQ folder.");
        var text = store.Read(folder, backup: true);
        var saved = text == null ? null : DpiBackup.Parse(text, folder);
        DpiEntry ReadFile(string file) => new(file, store.Read(file), store.Read(file, machine: true));
        string launcher = Path.Combine(folder, "LaunchPad.exe");
        return new(folder, ReadFile(Path.Combine(folder, "eqgame.exe")),
            (saved?.Launcher ?? File.Exists(launcher)) ? ReadFile(launcher) : null, saved);
    }

    // Only called after confirmation. Keep a verified backup through partial writes and interrupted restores.
    internal void Apply(DpiPlan shown, bool restore)
    {
        lock (Gate)
        {
            if (!restore) ScreenInstallation.Validate(shown.Folder);
            var plan = Inspect(shown.Folder);
            if (plan != shown || !(restore ? plan.CanRestore : plan.CanRepair))
                throw new InvalidOperationException("DPI settings changed. Check scaling again before continuing.");
            var backup = plan.Backup ?? new DpiBackup(plan.Folder, plan.Launcher != null,
                plan.Game.User, plan.Launcher?.User, DateTime.UtcNow.Ticks);
            string text = JsonSerializer.Serialize(backup);
            if (!restore) Change(plan.Folder, null, text, backup: true);
            var written = new Stack<(DpiEntry File, string? Value)>();
            try
            {
                foreach (var file in plan.Files)
                {
                    string? next = restore ? plan.Original(file) : DpiEntry.WindowsScaling(file.User);
                    if (next == file.User) continue;
                    written.Push((file, next));
                    Change(file.File, file.User, next);
                }
                if (restore) Change(plan.Folder, text, null, backup: true);
            }
            catch (Exception error) when (Recoverable(error))
            {
                bool incomplete = false;
                foreach (var (file, value) in written)
                {
                    try
                    {
                        if (store.Read(file.File) != file.User) Change(file.File, value, file.User);
                    }
                    catch (Exception failure) when (Recoverable(failure)) { incomplete = true; }
                }
                throw new InvalidOperationException(incomplete
                    ? "Some DPI settings could not be rolled back. Recheck the backup before restarting."
                    : "DPI change failed. Previous settings retained. Check permissions and use Restore original settings to clear the backup.", error);
            }
        }
    }

    private void Change(string path, string? expected, string? value, bool backup = false)
    {
        if (store.Read(path, backup: backup) != expected)
            throw new InvalidOperationException("Compatibility settings changed. Check DPI scaling again.");
        store.Write(path, value, backup);
        if (store.Read(path, backup: backup) != value)
            throw new IOException("Could not verify the DPI change.");
    }

    internal static bool Recoverable(Exception e) => e is InvalidOperationException or IOException or InvalidDataException
        or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException
        or NotSupportedException or System.Security.SecurityException;
}
