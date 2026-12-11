using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace TeamBar;

internal static class ContributionLifetimeTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    internal static async Task Run(string directory, Action<bool, string> check)
    {
        const string endpoint = "https://lifetime-fixture.invalid/api/contributions/v1/catalog";
        string token = "dkpc_" + new string('a', 32) + "_" + new string('A', 43);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetime = new ContributionLifetime();
        int originalRequests = 0, replacementRequests = 0, skippedFactory = 0, replacementFactory = 0;
        var original = lifetime.Open(() => new ContributionDestinations(directory, _ => new Handler(async (_, cancel) =>
        {
            Interlocked.Increment(ref originalRequests); entered.TrySetResult();
            using var observeCancellation = cancel.Register(() => cancelled.TrySetResult());
            await drain.Task;
            cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The retired sender must not complete an upload.");
        })));
        ContributionSession? skipped = null, replacement = null;
        try
        {
            var first = await original.Ready.WaitAsync(TimeSpan.FromSeconds(6));
            var client = first.All.Single(d => d.Id == "dkp").Client;
            await client.ConfigureAsync(true, endpoint, token);
            var payload = JsonSerializer.SerializeToElement(new { itemId = 701, name = "Lifetime fixture item" });
            await client.Enqueue([new("item", 701, ContributionPayload.Fingerprint(payload), payload, new("Lifetime fixture", "Live"))]);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(6));
            original.Dispose();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(6));
            var shutdown = lifetime.WaitForShutdown();
            check(!original.Completion.IsCompleted && !shutdown.IsCompleted,
                "collector shutdown remains pending while an HTTP cancellation is still draining");

            skipped = lifetime.Open(() =>
            {
                Interlocked.Increment(ref skippedFactory);
                return new ContributionDestinations(directory, _ => new Handler((_, _) =>
                    throw new InvalidOperationException("Cancelled reopen must not start a sender.")));
            });
            skipped.Dispose(); // Closing a queued reopen must not let the next one skip the old lease.
            bool replacementWaited = false;
            replacement = lifetime.Open(() =>
            {
                Interlocked.Increment(ref replacementFactory);
                replacementWaited = original.Completion.IsCompleted && skipped.Completion.IsCompleted;
                return new ContributionDestinations(directory, _ => new Handler(async (request, cancel) =>
                {
                    Interlocked.Increment(ref replacementRequests);
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancel));
                    var records = body.RootElement.GetProperty("items").EnumerateArray().Select((record, index) => new
                    { id = (index + 1).ToString("x32"), kind = "item", entityId = record.GetProperty("itemId").GetInt32(), status = "pending", duplicate = false }).ToArray();
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(JsonSerializer.Serialize(new { schemaVersion = 1, accepted = records.Length, duplicates = 0, records }), Encoding.UTF8, "application/json") };
                }));
            });
            check(!replacement.Ready.IsCompleted && !skipped.Completion.IsCompleted,
                "rapid collector reopen stays asynchronous and retains the previous sender through a cancelled intermediate reopen");
            drain.TrySetResult();
            var next = await replacement.Ready.WaitAsync(TimeSpan.FromSeconds(6));
            var nextClient = next.All.Single(d => d.Id == "dkp").Client;
            long deadline = Environment.TickCount64 + 6000;
            while (nextClient.Status.PendingCount != 0 || nextClient.Status.LastUploadAtUtc is null)
            {
                if (Environment.TickCount64 >= deadline) throw new InvalidOperationException("Reopened collector did not drain the retained observation.");
                await Task.Delay(10);
            }
            check(replacementWaited && skippedFactory == 0 && replacementFactory == 1 && !nextClient.Status.NeedsAttention
                && nextClient.Recent.Length == 1 && originalRequests == 1 && replacementRequests == 1,
                "reopening acquires the released sender lease and delivers its retained observation once without manual retry");
            check(!shutdown.IsCompleted, "application shutdown also waits for a successor opened while the previous collector was draining");
            replacement.Dispose();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(6));
            using var lease = new FileStream(Path.Combine(directory, "sender.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            check(lease.CanWrite, "completed contribution lifetime releases the final sender lease");
        }
        finally
        {
            drain.TrySetResult(); original.Dispose(); skipped?.Dispose(); replacement?.Dispose();
            await lifetime.WaitForShutdown().WaitAsync(TimeSpan.FromSeconds(6));
        }

        await InitializationClose(Path.Combine(directory, "initializing"), check);
    }

    private static async Task InitializationClose(string directory, Action<bool, string> check)
    {
        var lifetime = new ContributionLifetime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowCreate = new ManualResetEventSlim();
        ContributionDestinations Create() => new(directory, _ => new Handler((_, _) => throw new InvalidOperationException("Disabled fixture attempted HTTP.")));
        var first = lifetime.Open(() =>
        {
            entered.TrySetResult();
            if (!allowCreate.Wait(TimeSpan.FromSeconds(6))) throw new TimeoutException("Initialization fixture was not released.");
            return Create();
        });
        ContributionSession? next = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(6));
            first.Dispose();
            next = lifetime.Open(Create);
            check(!first.Completion.IsCompleted && !next.Ready.IsCompleted,
                "closing a collector during initialization retains ownership until its new clients have been disposed");
            allowCreate.Set();
            var client = await next.Ready.WaitAsync(TimeSpan.FromSeconds(6));
            check(first.Ready.IsCanceled && first.Completion.IsCompleted && client.All.All(d => !d.Client.Status.NeedsAttention),
                "a closed initializing collector cannot publish its clients or block the next collector's leases");
        }
        finally
        {
            allowCreate.Set(); first.Dispose(); next?.Dispose();
            await lifetime.WaitForShutdown().WaitAsync(TimeSpan.FromSeconds(6));
        }

        var failed = lifetime.Open(() => throw new IOException("Synthetic contribution initialization failure."));
        bool rejected = false;
        try { await failed.Ready.WaitAsync(TimeSpan.FromSeconds(6)); }
        catch (IOException) { rejected = true; }
        finally { failed.Dispose(); await failed.Completion.WaitAsync(TimeSpan.FromSeconds(6)); }
        using var retry = lifetime.Open(Create);
        try
        {
            var recovered = await retry.Ready.WaitAsync(TimeSpan.FromSeconds(6));
            check(rejected && recovered.All.All(d => !d.Client.Status.NeedsAttention),
                "failed initialization completes cleanup and allows a subsequent collector open to retry");
        }
        finally { retry.Dispose(); await lifetime.WaitForShutdown().WaitAsync(TimeSpan.FromSeconds(6)); }
    }
}
