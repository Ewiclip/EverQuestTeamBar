namespace TeamBar;

internal sealed class InputSettingsPendingException() : IOException("Saved input settings are updating.");
internal sealed class InputSettingsReadException(Exception cause) : IOException("Saved input settings could not be loaded.", cause);

internal static class SavedInputSettings
{
    internal static event Action<string>? Saved;
    internal static void NotifySaved(string path) => Saved?.Invoke(Path.GetFullPath(path));
    private static readonly Lazy<SavedInputSnapshot<SpellOverlayLibrary>> overlays = new(() =>
        new(Path.GetDirectoryName(SpellOverlayStore.DefaultPath)!,
            file => string.Equals(file, SpellOverlayStore.DefaultPath, StringComparison.OrdinalIgnoreCase),
            () => { var library = SpellOverlayStore.Load(SpellOverlayStore.DefaultPath).Library;
                return library.Containers is null ? library : library with { Overlays = SpellContainers.Active(library) }; }));
    internal static SpellOverlayLibrary ReadOverlays() => overlays.Value.Read();
}

// Readers only use the published snapshot. Saves refresh it immediately; the
// watcher covers saves/imports from another process without polling the disk.
internal sealed class SavedInputSnapshot<T> : IDisposable where T : class
{
    private sealed record State(T? Value, Exception? Error = null, bool Pending = false);
    private State? state;
    private readonly object refreshGate = new();
    private readonly Func<T> load;
    private readonly Func<string, bool> matches;
    private readonly FileSystemWatcher watcher;
    private readonly System.Threading.Timer refreshTimer;
    private bool disposed;
    private int revision;
    private int retryCount;
    internal SavedInputSnapshot(string directory, Func<string, bool> matches, Func<T> load)
    {
        this.matches = matches; this.load = load;
        refreshTimer = new(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        watcher = new(directory) { IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
        watcher.Changed += (_, e) => { if (!Directory.Exists(e.FullPath)) Changed(e.FullPath); };
        watcher.Created += (_, e) => Changed(e.FullPath);
        watcher.Deleted += (_, e) => Changed(e.FullPath);
        watcher.Renamed += (_, e) => { Changed(e.OldFullPath); Changed(e.FullPath); };
        watcher.Error += (_, _) => Schedule();
        SavedInputSettings.Saved += OnSaved;
        watcher.EnableRaisingEvents = true;
        Refresh();
    }
    internal T Read()
    {
        var snapshot = Volatile.Read(ref state);
        if (snapshot is null || snapshot.Pending) throw new InputSettingsPendingException();
        if (snapshot.Error is { } error) throw new InputSettingsReadException(error);
        return snapshot.Value!;
    }
    private void Changed(string path) { if (matches(path)) Schedule(); }
    private void OnSaved(string path)
    {
        if (!matches(path)) return;
        Interlocked.Increment(ref revision);
        Interlocked.Exchange(ref retryCount, 0);
        Refresh();
    }
    private void Schedule()
    {
        lock (refreshGate)
        {
            if (disposed) return;
            Interlocked.Increment(ref revision);
            retryCount = 0;
            Volatile.Write(ref state, new(null, Pending: true));
            refreshTimer.Change(50, Timeout.Infinite);
        }
    }
    private void Refresh()
    {
        lock (refreshGate)
        {
            if (disposed) return;
            int before = Volatile.Read(ref revision);
            State next;
            try { next = new(load()); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 && ++retryCount <= 20)
            {
                next = new(null, Pending: true);
                refreshTimer.Change(100, Timeout.Infinite);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                or InvalidDataException or InvalidOperationException or ArgumentException)
            { next = new(null, error); }
            if (before == Volatile.Read(ref revision)) Volatile.Write(ref state, next);
        }
    }
    public void Dispose()
    {
        lock (refreshGate)
        {
            disposed = true; SavedInputSettings.Saved -= OnSaved;
            watcher.Dispose(); refreshTimer.Dispose();
        }
    }
}
