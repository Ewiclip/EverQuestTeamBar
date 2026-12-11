using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace TeamBar;

internal sealed record GameViewTraceSource(long Window, int Pid, long StartedUtcTicks, string Character);
internal sealed record GameViewTraceEntry(long Sequence, long? OperationId, DateTimeOffset AtUtc,
    long MonotonicMilliseconds, int ThreadId, string Kind, string? Operation, string Reason, string Detail,
    GameViewTraceSource? Source, bool? Success = null, int? NativeError = null);
internal sealed record GameViewTraceSnapshot(int SchemaVersion, string SessionId, string BuildId,
    string AppVersion, string Purpose, DateTimeOffset WrittenAtUtc, long DroppedRecords, GameViewTraceEntry[] Records)
{
    public GameViewTraceEntry[] PendingOperations { get; init; } = [];
    public int OmittedPendingOperations { get; init; }
}
internal sealed record GameViewTraceIncident(string IncidentId, DateTimeOffset AtUtc, string State,
    string Detail, GameViewTraceSource Source, GameViewTraceSnapshot Activity);

// The trace records Team Bar's requests and observed exits, not a conclusion
// about crash causality. It never reads game memory or uploads its local files.
internal sealed class GameViewTrace : IDisposable
{
    internal const int MaximumRecords = 512, MaximumIncidentRecords = 256, MaximumIncidents = 10;
    internal const int MaximumPendingOperations = 128;
    private const int MaximumSources = 128, MaximumDetail = 1024, MaximumReason = 512;
    private const long MaximumIncidentFileBytes = 16 * 1024 * 1024;
    private sealed record Context(GameViewTrace Trace, string Reason);
    private sealed class PathState { internal readonly object Gate = new(); internal string? LatestSession; }
    private static readonly AsyncLocal<Context?> ambient = new();
    private static readonly ConcurrentDictionary<string, PathState> paths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string buildId = typeof(GameViewTrace).Module.ModuleVersionId.ToString("D");
    private static readonly string appVersion = typeof(GameViewTrace).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
        typeof(GameViewTrace).Assembly.GetName().Version?.ToString() ?? "unknown";
    private readonly object gate = new();
    private readonly Queue<GameViewTraceEntry> records = new();
    private readonly Dictionary<long, GameViewTraceEntry> pendingOperations = new();
    private readonly Dictionary<long, GameViewTraceSource> currentSources = new();
    private readonly Dictionary<(long Window, int Pid, long Started), GameViewTraceSource> sourceHistory = new();
    private readonly Queue<(long Window, int Pid, long Started)> sourceOrder = new();
    private readonly HashSet<(long Window, int Pid, long Started, string State)> reportedLosses = new();
    private readonly Queue<(long Window, int Pid, long Started, string State)> lossOrder = new();
    private readonly string sessionId = Guid.NewGuid().ToString("N");
    private readonly string purpose;
    private readonly string? activityPath, exitsPath;
    private readonly PathState? pathState;
    private readonly System.Threading.Timer? timer;
    private long sequence, operationSequence, droppedRecords, writtenSequence;
    private int omittedPendingOperations;
    private bool disposed;

    internal GameViewTrace(string directory, string purpose)
    {
        int savedError = Marshal.GetLastPInvokeError();
        this.purpose = Bound(purpose, MaximumReason);
        try
        {
            string fullDirectory = Path.GetFullPath(directory);
            activityPath = Path.Combine(fullDirectory, "screen-layout-activity.json");
            exitsPath = Path.Combine(fullDirectory, "screen-layout-client-exits.json");
            pathState = paths.GetOrAdd(fullDirectory, _ => new());
            lock (pathState.Gate) pathState.LatestSession = sessionId;
            Event("trace-started", this.purpose);
            timer = new(_ => Flush(), null, 2000, 2000);
        }
        catch (Exception) { /* Diagnostics must not prevent starting a layout. */ }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    private static string Bound(string? value, int length) => value is null ? "" : value[..Math.Min(length, value.Length)];

    internal IDisposable Enter(string reason)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            var previous = ambient.Value;
            string combined = previous?.Trace == this ? previous.Reason + " > " + reason : reason;
            // Keep the innermost operation's reason when deep nesting is bounded.
            if (combined.Length > MaximumReason) combined = combined[^MaximumReason..];
            ambient.Value = new(this, combined);
            return new Scope(previous);
        }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    private sealed class Scope(Context? previous) : IDisposable
    {
        private bool ended;
        public void Dispose()
        {
            if (ended) return;
            int savedError = Marshal.GetLastPInvokeError();
            try { ended = true; ambient.Value = previous; }
            finally { Marshal.SetLastPInvokeError(savedError); }
        }
    }

    internal void Register(nint window, int pid, long started, string character)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            if (window == 0 || pid <= 0) return;
            var source = new GameViewTraceSource(window.ToInt64(), pid, started, Bound(character, 128));
            lock (gate)
            {
                if (disposed || currentSources.GetValueOrDefault(source.Window) == source) return;
                var key = (source.Window, pid, started);
                if (!sourceHistory.ContainsKey(key)) sourceOrder.Enqueue(key);
                sourceHistory[key] = source;
                currentSources[source.Window] = source;
                while (sourceOrder.Count > MaximumSources)
                {
                    var expired = sourceOrder.Dequeue();
                    sourceHistory.Remove(expired);
                    if (currentSources.TryGetValue(expired.Window, out var current) &&
                        current.Pid == expired.Pid && current.StartedUtcTicks == expired.Started)
                        currentSources.Remove(expired.Window);
                }
                AddLocked("source-registered", null, null, Reason(), "Registered layout source.", source);
            }
        }
        catch (Exception) { }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    internal static void RegisterCurrent(nint window, int pid, long started, string character) =>
        ambient.Value?.Trace.Register(window, pid, started, character);

    internal void Unregister(nint window, int pid, long started)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            lock (gate)
            {
                if (disposed || !currentSources.TryGetValue(window.ToInt64(), out var source) ||
                    source.Pid != pid || source.StartedUtcTicks != started) return;
                AddLocked("source-unregistered", null, null, Reason(), "Source no longer managed by this layout.", source);
                currentSources.Remove(window.ToInt64());
            }
        }
        catch (Exception) { }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    private string Reason() => ambient.Value is { } context && context.Trace == this ? context.Reason : purpose;

    internal static Operation? Begin(nint window, string operation, string details)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            if (ambient.Value is not { } context) return null;
            var trace = context.Trace;
            lock (trace.gate)
            {
                if (trace.disposed || !trace.currentSources.TryGetValue(window.ToInt64(), out var source)) return null;
                long id = ++trace.operationSequence;
                string name = Bound(operation, 96), reason = Bound(context.Reason, MaximumReason);
                var begin = trace.AddLocked("native-begin", name, id, reason, details, source)!;
                // A slow native call must survive unrelated renderer chatter
                // even after its begin has fallen out of the recent ring. Keep
                // the oldest active requests; disclose any bounded overflow.
                bool retainedPending = trace.pendingOperations.Count < MaximumPendingOperations;
                if (retainedPending) trace.pendingOperations.Add(id, begin);
                else trace.omittedPendingOperations++;
                return new(trace, id, source, name, reason, retainedPending);
            }
        }
        catch (Exception) { return null; }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    internal sealed class Operation(GameViewTrace trace, long id, GameViewTraceSource source, string name, string reason,
        bool retainedPending) : IDisposable
    {
        private int ended;
        internal void Complete(bool success, int? nativeError = null, string? detail = null)
        {
            int savedError = Marshal.GetLastPInvokeError();
            try
            {
                if (Interlocked.Exchange(ref ended, 1) != 0) return;
                trace.FinishOperation("native-end", name, id, reason, detail ?? "Native call returned.", source,
                    retainedPending, success, nativeError);
            }
            catch (Exception) { }
            finally { Marshal.SetLastPInvokeError(savedError); }
        }
        public void Dispose()
        {
            int savedError = Marshal.GetLastPInvokeError();
            try
            {
                if (Interlocked.Exchange(ref ended, 1) != 0) return;
                trace.FinishOperation("native-incomplete", name, id, reason, "Operation scope ended without a native result.",
                    source, retainedPending);
            }
            catch (Exception) { }
            finally { Marshal.SetLastPInvokeError(savedError); }
        }
    }

    internal void Event(string kind, string detail, nint window = 0)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            lock (gate)
                AddLocked(kind, null, null, Reason(), detail, currentSources.GetValueOrDefault(window.ToInt64()));
        }
        catch (Exception) { }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    private void FinishOperation(string kind, string operation, long id, string reason, string detail,
        GameViewTraceSource source, bool retainedPending, bool? success = null, int? nativeError = null)
    {
        lock (gate)
        {
            if (retainedPending) pendingOperations.Remove(id);
            else if (omittedPendingOperations > 0) omittedPendingOperations--;
            AddLocked(kind, operation, id, reason, detail, source, success, nativeError);
        }
    }

    private GameViewTraceEntry? AddLocked(string kind, string? operation, long? id, string reason, string detail,
        GameViewTraceSource? source, bool? success = null, int? nativeError = null)
    {
        if (disposed) return null;
        var entry = new GameViewTraceEntry(++sequence, id, DateTimeOffset.UtcNow, Environment.TickCount64,
            Environment.CurrentManagedThreadId, Bound(kind, 96), operation, Bound(reason, MaximumReason),
            Bound(detail, MaximumDetail), source, success, nativeError);
        records.Enqueue(entry);
        while (records.Count > MaximumRecords) { records.Dequeue(); droppedRecords++; }
        return entry;
    }

    // A source can lose its HWND before its process actually terminates. Keep
    // those observations separate; neither a closed window nor an exit alone
    // establishes that the game crashed or what caused it.
    internal void SourceLost(nint window, string state, string detail, int? expectedPid = null, long? expectedStarted = null)
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            GameViewTraceIncident incident;
            lock (gate)
            {
                if (disposed) return;
                GameViewTraceSource? source = expectedPid is { } pid && expectedStarted is { } started
                    ? sourceHistory.GetValueOrDefault((window.ToInt64(), pid, started))
                    : currentSources.GetValueOrDefault(window.ToInt64());
                if (source is null) return;
                string boundedState = Bound(state, 96);
                var key = (source.Window, source.Pid, source.StartedUtcTicks, boundedState);
                if (!reportedLosses.Add(key)) return;
                lossOrder.Enqueue(key);
                while (lossOrder.Count > MaximumSources * 4) reportedLosses.Remove(lossOrder.Dequeue());
                AddLocked("source-lost", null, null, Reason(), boundedState + ": " + detail, source);
                incident = new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, boundedState,
                    Bound(detail, MaximumDetail), source, SnapshotLocked(MaximumIncidentRecords));
            }
            try { PersistIncident(incident); }
            catch (Exception) { /* Still flush activity if the incident file alone is unavailable. */ }
            Flush();
        }
        catch (Exception) { /* An unavailable log cannot affect survivor cleanup. */ }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    private GameViewTraceSnapshot SnapshotLocked(int limit) => new(1, sessionId, buildId, appVersion,
        purpose, DateTimeOffset.UtcNow, droppedRecords + Math.Max(0, records.Count - limit), records.TakeLast(limit).ToArray())
    {
        PendingOperations = pendingOperations.Values.OrderBy(item => item.Sequence).ToArray(),
        OmittedPendingOperations = omittedPendingOperations
    };

    private void PersistIncident(GameViewTraceIncident incident)
    {
        if (pathState is null || exitsPath is null) return;
        lock (pathState.Gate)
        {
            GameViewTraceIncident[] prior = [];
            if (File.Exists(exitsPath) && new FileInfo(exitsPath).Length <= MaximumIncidentFileBytes)
                try { prior = JsonSerializer.Deserialize<GameViewTraceIncident[]>(File.ReadAllBytes(exitsPath)) ?? []; }
                catch (JsonException) { }
            // Re-read under the shared path gate so two exited processes or two
            // replacing layout sessions cannot overwrite one another's incident.
            WindowLayouts.SaveJson(exitsPath, prior.Where(item => item is not null).Append(incident)
                .OrderBy(item => item.AtUtc).TakeLast(MaximumIncidents).ToArray());
        }
    }

    internal void Flush()
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            if (pathState is null || activityPath is null) return;
            lock (pathState.Gate)
            {
                // A retired session's late Dispose must not replace a newer
                // active session's log. Exit incidents remain independent.
                if (pathState.LatestSession != sessionId) return;
                GameViewTraceSnapshot snapshot;
                long through;
                lock (gate)
                {
                    through = sequence;
                    if (through == writtenSequence) return;
                    snapshot = SnapshotLocked(MaximumRecords);
                }
                WindowLayouts.SaveJson(activityPath, snapshot);
                lock (gate) writtenSequence = through;
            }
        }
        catch (Exception) { /* Including an interrupted/corrupt/inaccessible log. */ }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }

    public void Dispose()
    {
        int savedError = Marshal.GetLastPInvokeError();
        try
        {
            lock (gate)
            {
                if (disposed) return;
                AddLocked("trace-ended", null, null, Reason(), "Screen-layout tracing session ended.", null);
                disposed = true;
            }
            timer?.Dispose();
            Flush();
        }
        catch (Exception) { }
        finally { Marshal.SetLastPInvokeError(savedError); }
    }
}
