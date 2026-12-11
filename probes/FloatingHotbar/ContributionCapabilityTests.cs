using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace TeamBar;

internal static class ContributionCapabilityTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK)
    { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    internal static async Task Run(string directory, Action<bool, string> check)
    {
        const string endpoint = "https://capability.invalid/api/contributions/v1/catalog";
        long clock = 0; int requests = 0; bool supported = false;
        using var client = new ContributionClient(Path.Combine(directory, "cache"), new Handler((request, _) =>
        {
            requests++;
            check(request.Method == HttpMethod.Get && request.Headers.Authorization is null && request.Content is null
                && request.RequestUri!.AbsoluteUri == endpoint + "/capabilities",
                "capability lookup sends only unauthenticated metadata GET to the configured endpoint");
            return Task.FromResult(supported ? Json("{\"schemaVersion\":1,\"itemDetailVersion\":2}") : new HttpResponseMessage(HttpStatusCode.NotFound));
        })) { CapabilityClock = () => clock };
        await client.ConfigureAsync(true, endpoint, "capability-test-key");
        check(!await client.SupportsExtendedItemDetails(client.Settings, default)
            && !await client.SupportsExtendedItemDetails(client.Settings, default) && requests == 1
            && client.ExtendedItemDetailsNeedReceiverUpdate && !client.Status.NeedsAttention,
            "an older receiver falls back and caches the result without pausing the upload queue");
        supported = true; clock = 60_001;
        check(await client.SupportsExtendedItemDetails(client.Settings, default)
            && await client.SupportsExtendedItemDetails(client.Settings, default) && requests == 2
            && !client.ExtendedItemDetailsNeedReceiverUpdate && client.ItemEffectsNeedReceiverUpdate,
            "a deployed stats-only upgrade is detected and cached without implying effect support");
        var oldSettings = client.Settings;
        await client.ConfigureAsync(true, endpoint, "different-capability-key");
        check(!await client.SupportsExtendedItemDetails(oldSettings, default)
            && await client.SupportsExtendedItemDetails(client.Settings, default) && requests == 3,
            "capability results are scoped to current settings and cannot authorize a retired account");
        await client.ConfigureAsync(false, endpoint, null);
        check(!await client.SupportsExtendedItemDetails(client.Settings, default) && requests == 3,
            "disabled sharing makes no capability request");
        client.Dispose(); await client.Completion;

        int index = 0;
        foreach (string body in new[] { "{}", "not json", "{\"schemaVersion\":2,\"itemDetailVersion\":2}",
            "{\"schemaVersion\":1,\"itemDetailVersion\":3}", "{\"schemaVersion\":1,\"itemDetailVersion\":\"2\"}", new string('x', 5000) })
        {
            using var invalid = new ContributionClient(Path.Combine(directory, "invalid-" + index++),
                new Handler((_, _) => Task.FromResult(Json(body))));
            await invalid.ConfigureAsync(true, endpoint, "capability-test-key");
            check(!await invalid.SupportsExtendedItemDetails(invalid.Settings, default) && !invalid.Status.NeedsAttention,
                "invalid, unsupported or oversized capability metadata preserves legacy uploads: " + index);
            invalid.Dispose(); await invalid.Completion;
        }

        using var stalled = new ContributionClient(Path.Combine(directory, "timeout"), new Handler(async (_, token) =>
        { await Task.Delay(Timeout.Infinite, token); return Json("{}"); })) { CapabilityTimeout = TimeSpan.FromMilliseconds(40) };
        await stalled.ConfigureAsync(true, endpoint, "capability-test-key");
        check(!await stalled.SupportsExtendedItemDetails(stalled.Settings, default) && !stalled.Status.NeedsAttention,
            "capability timeout falls back without holding or pausing contribution uploads");
        stalled.Dispose(); await stalled.Completion;

        await TestScopeAndCancellation(directory, check);
        await TestRouting(directory, check);
    }

    private static async Task TestScopeAndCancellation(string directory, Action<bool, string> check)
    {
        const string first = "https://first-capability.invalid/api/contributions/v1/catalog";
        const string second = "https://second-capability.invalid/api/contributions/v1/catalog";
        int requests = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new ContributionClient(Path.Combine(directory, "scope"), new Handler(async (request, _) =>
        {
            requests++;
            if (request.RequestUri!.AbsoluteUri == first + "/capabilities")
            {
                entered.TrySetResult(); await release.Task;
                return Json("{\"schemaVersion\":1,\"itemDetailVersion\":2,\"itemEffectsVersion\":1}");
            }
            return Json("{\"schemaVersion\":1,\"itemDetailVersion\":\"2\",\"itemEffectsVersion\":1}");
        }));
        await client.ConfigureAsync(true, first, "first-key");
        var retired = client.Settings;
        var lookup = client.GetReceiverCapabilities(retired, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await client.ConfigureAsync(true, second, "second-key");
        release.TrySetResult();
        check(await lookup == new ContributionReceiverCapabilities() && !client.ExtendedItemDetailsNeedReceiverUpdate
            && !client.ItemEffectsNeedReceiverUpdate,
            "a delayed metadata response cannot populate capability state after the endpoint changes");
        var current = await client.GetReceiverCapabilities(client.Settings, default);
        check(current == new ContributionReceiverCapabilities(false, true) && requests == 2
            && client.ExtendedItemDetailsNeedReceiverUpdate && !client.ItemEffectsNeedReceiverUpdate,
            "the replacement endpoint is checked independently and malformed stats metadata does not erase valid effect support");
        await client.ConfigureAsync(false, second, null);
        check(await client.GetReceiverCapabilities(client.Settings, default) == new ContributionReceiverCapabilities() && requests == 2,
            "turning sharing off invalidates both feature grants without issuing another request");
        await client.ConfigureAsync(true, second, null);
        check(await client.GetReceiverCapabilities(client.Settings, default) == new ContributionReceiverCapabilities(false, true) && requests == 3,
            "turning sharing back on checks capabilities for its new settings epoch");
        client.Dispose(); await client.Completion;

        using var cancellation = new CancellationTokenSource();
        var cancelEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelled = new ContributionClient(Path.Combine(directory, "caller-cancel"), new Handler(async (_, token) =>
        { cancelEntered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return Json("{}"); }));
        await cancelled.ConfigureAsync(true, first, "cancel-key");
        lookup = cancelled.GetReceiverCapabilities(cancelled.Settings, cancellation.Token);
        await cancelEntered.Task.WaitAsync(TimeSpan.FromSeconds(3)); cancellation.Cancel();
        bool propagated = false;
        try { await lookup; } catch (OperationCanceledException) { propagated = true; }
        check(propagated && !cancelled.Status.NeedsAttention && !cancelled.ExtendedItemDetailsNeedReceiverUpdate
            && !cancelled.ItemEffectsNeedReceiverUpdate,
            "caller cancellation propagates without caching a false compatibility result or pausing contributions");
        cancelled.Dispose(); await cancelled.Completion;

        var closingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var closing = new ContributionClient(Path.Combine(directory, "lifetime-cancel"), new Handler(async (_, token) =>
        { closingEntered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return Json("{}"); }));
        await closing.ConfigureAsync(true, first, "closing-key");
        lookup = closing.GetReceiverCapabilities(closing.Settings, default);
        await closingEntered.Task.WaitAsync(TimeSpan.FromSeconds(3)); closing.Dispose();
        propagated = false;
        try { await lookup.WaitAsync(TimeSpan.FromSeconds(3)); } catch (OperationCanceledException) { propagated = true; }
        await closing.Completion;
        check(propagated && !closing.ExtendedItemDetailsNeedReceiverUpdate && !closing.ItemEffectsNeedReceiverUpdate,
            "closing the contribution client cancels metadata work without granting or caching receiver features");
    }

    private static async Task TestRouting(string directory, Action<bool, string> check)
    {
        foreach (var advertise in new (string Name, bool Stats, bool Effects)[] { ("legacy", false, false),
            ("stats-only", true, false), ("effects-only", false, true), ("both", true, true) })
        {
            var gets = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            var postCounts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            var posts = new System.Collections.Concurrent.ConcurrentDictionary<string, JsonElement>();
            var metadataValid = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            string Endpoint(string id) => "https://" + id + "-capability.invalid/api/contributions/v1/catalog";
            using var destinations = new ContributionDestinations(Path.Combine(directory, "route-" + advertise.Name),
                id => new Handler(async (request, token) =>
                {
                    if (request.Method == HttpMethod.Get)
                    {
                        gets.AddOrUpdate(id, 1, (_, count) => count + 1);
                        metadataValid[id] = request.Headers.Authorization is null && request.Content is null
                            && request.RequestUri!.AbsoluteUri == Endpoint(id) + "/capabilities";
                        if (!metadataValid[id]) throw new InvalidOperationException("Capability metadata used the wrong endpoint or included credentials.");
                        if (!advertise.Stats && !advertise.Effects) return new HttpResponseMessage(HttpStatusCode.NotFound);
                        return Json(JsonSerializer.Serialize(new { schemaVersion = 1,
                            itemDetailVersion = advertise.Stats ? 2 : 1, itemEffectsVersion = advertise.Effects ? 1 : 0 }));
                    }
                    if (request.RequestUri!.AbsoluteUri != Endpoint(id) || request.Headers.Authorization?.Parameter != "capability-key-" + id)
                        throw new InvalidOperationException("Item upload used another destination's endpoint or credential.");
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
                    posts[id] = body.RootElement.GetProperty("items")[0].Clone();
                    postCounts.AddOrUpdate(id, 1, (_, count) => count + 1);
                    return Json("{\"schemaVersion\":1,\"accepted\":1,\"duplicates\":0,\"records\":[{\"id\":\"01234567890123456789012345678901\",\"kind\":\"item\",\"entityId\":173985,\"status\":\"pending\",\"duplicate\":false}]}");
                }));
            await destinations.Ready;
            foreach (var destination in destinations.All)
                await destination.Client.ConfigureAsync(true, Endpoint(destination.Id), "capability-key-" + destination.Id);
            var payload = JsonSerializer.SerializeToElement(new { itemId = 173985, name = "Fixture augment",
                candidateDetails = new { armorClass = 52, weightTenths = 1 },
                effects = new[] { new { kind = "Focus", spellId = 75253 } } });
            var observation = new ContributionRecord("item", 173985, ContributionPayload.Fingerprint(payload), payload, new("Fixture", "Live"));
            check((await destinations.Enqueue([observation], destinations.Snapshot(), default)).Length == 0,
                "routing accepts the observation with independent receiver features " + advertise.Name);
            long deadline = Environment.TickCount64 + 4000;
            while (destinations.All.Any(d => d.Client.Recent.Length == 0))
            {
                if (Environment.TickCount64 >= deadline) throw new InvalidOperationException("Capability routing receipt timed out.");
                await Task.Delay(10);
            }
            check(gets.GetValueOrDefault("eqtradeskills") == 1 && gets.GetValueOrDefault("dkp") == 1
                && metadataValid.Count == 2 && metadataValid.Values.All(valid => valid)
                && posts["eqtradeskills"].GetProperty("candidateDetails").TryGetProperty("weightTenths", out _) == advertise.Stats
                && posts["eqtradeskills"].TryGetProperty("effects", out _)
                && posts["dkp"].GetProperty("candidateDetails").TryGetProperty("weightTenths", out _) == advertise.Stats
                && posts["dkp"].TryGetProperty("effects", out _) == advertise.Effects
                && destinations.All.All(d => d.Client.Status.PendingCount == 0 && !d.Client.Status.NeedsAttention),
                "actual queues honor stats and effects separately while preserving EQTradeskills legacy effects: " + advertise.Name);
            check(destinations.All.All(destination => destination.Client.Recent.Single().Record.Fingerprint
                == ContributionPayload.ForReceiver(observation, advertise.Stats, destination.Id == "eqtradeskills" || advertise.Effects).Fingerprint),
                "receipts and deduplication use the exact negotiated payload fingerprint: " + advertise.Name);
            await destinations.Enqueue([observation], destinations.Snapshot(), default);
            check(gets.Values.Sum() == 2 && postCounts.Values.Sum() == 2
                && destinations.All.All(destination => destination.Client.Status.PendingCount == 0),
                "repeat observations use cached capabilities and remain acknowledged: " + advertise.Name);
            foreach (var destination in destinations.All)
                await destination.Client.ConfigureAsync(true, Endpoint(destination.Id), null,
                    data: new ContributionDataSelection(Items: false, Spells: true, Recipes: false));
            await destinations.Enqueue([observation], destinations.Snapshot(), default);
            check(gets.Values.Sum() == 2 && postCounts.Values.Sum() == 2
                && destinations.All.All(destination => destination.Client.Settings.Enabled && !destination.Client.Settings.Data.Items
                    && destination.Client.Status.PendingCount == 0),
                "a destination with Items disabled neither negotiates item extensions nor uploads the observation: " + advertise.Name);
            destinations.Dispose(); await destinations.Completion;
        }
    }
}
