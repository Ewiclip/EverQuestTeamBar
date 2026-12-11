namespace TeamBar;

// Collector windows may close before an HTTP cancellation has finished. Keep the
// sender's lifetime above those windows so a replacement never races its lease.
internal sealed class ContributionLifetime
{
    internal static ContributionLifetime Shared { get; } = new();
    private readonly object sync = new();
    private Task completion = Task.CompletedTask;
    internal Task Completion { get { lock (sync) return completion; } }

    internal async Task WaitForShutdown()
    {
        while (true)
        {
            var pending = Completion;
            await pending.ConfigureAwait(false);
            lock (sync) if (ReferenceEquals(pending, completion)) return;
        }
    }

    internal ContributionSession Open(Func<ContributionDestinations>? create = null)
    {
        lock (sync)
        {
            var session = new ContributionSession(completion, create ?? (() => new ContributionDestinations()));
            completion = session.Completion;
            return session;
        }
    }
}

internal sealed class ContributionSession : IDisposable
{
    private readonly TaskCompletionSource<ContributionDestinations> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<ContributionDestinations> Ready => ready.Task;
    internal Task Completion { get; }

    internal ContributionSession(Task previous, Func<ContributionDestinations> create) => Completion = Run(previous, create);

    private async Task Run(Task previous, Func<ContributionDestinations> create)
    {
        ContributionDestinations? client = null;
        try
        {
            // Even a session closed while waiting must retain its predecessor in
            // the chain; otherwise the next reopen could skip that live sender.
            try { await previous.ConfigureAwait(false); }
            catch { /* The previous session finished cleanup; a new open may retry. */ }
            if (closed.Task.IsCompleted) { ready.TrySetCanceled(); return; }
            client = await Task.Run(create).ConfigureAwait(false);
            await client.Ready.ConfigureAwait(false);
            if (closed.Task.IsCompleted) { ready.TrySetCanceled(); return; }
            ready.TrySetResult(client);
            await closed.Task.ConfigureAwait(false);
        }
        catch (Exception error) { ready.TrySetException(error); }
        finally
        {
            if (client is not null)
            {
                client.Dispose();
                await client.Completion.ConfigureAwait(false);
            }
        }
    }

    public void Dispose() => closed.TrySetResult();
}
