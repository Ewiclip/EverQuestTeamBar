using System.Net.Http;
using System.Text.Json;

namespace TeamBar;

internal sealed record ContributionReceiverCapabilities(bool ExtendedItemDetails = false, bool ItemEffects = false);

internal sealed partial class ContributionClient
{
    private readonly SemaphoreSlim capabilityGate = new(1, 1);
    private ContributionSettings? capabilitySettings;
    private ContributionReceiverCapabilities receiverCapabilities = new();
    private long nextCapabilityCheck;
    internal Func<long> CapabilityClock { get; init; } = () => Environment.TickCount64;
    internal TimeSpan CapabilityTimeout { get; init; } = TimeSpan.FromSeconds(2);
    internal bool ExtendedItemDetailsNeedReceiverUpdate => ReferenceEquals(capabilitySettings, Settings) && !receiverCapabilities.ExtendedItemDetails;
    internal bool ItemEffectsNeedReceiverUpdate => ReferenceEquals(capabilitySettings, Settings) && !receiverCapabilities.ItemEffects;

    // Older deployments reject extra candidate fields. A small, unauthenticated
    // metadata request enables only advertised wire extensions; failure keeps
    // its existing payload and acknowledged fingerprints intact.
    internal async Task<bool> SupportsExtendedItemDetails(ContributionSettings expected, CancellationToken cancel) =>
        (await GetReceiverCapabilities(expected, cancel).ConfigureAwait(false)).ExtendedItemDetails;

    internal async Task<ContributionReceiverCapabilities> GetReceiverCapabilities(ContributionSettings expected, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token);
        await capabilityGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(expected, Settings) || !expected.Enabled || !expected.HasApiKey) return new();
            if (ReferenceEquals(capabilitySettings, expected) && CapabilityClock() < nextCapabilityCheck)
                return receiverCapabilities;
            var supported = new ContributionReceiverCapabilities();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
            timeout.CancelAfter(CapabilityTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, expected.Endpoint.TrimEnd('/') + "/capabilities");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
                    && response.Content.Headers.ContentLength is not > 4096)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    using var bytes = new MemoryStream();
                    var buffer = new byte[1024];
                    int count;
                    while ((count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        if (bytes.Length + count > 4096) break;
                        bytes.Write(buffer, 0, count);
                    }
                    if (count == 0)
                    {
                        using var json = JsonDocument.Parse(bytes.ToArray());
                        var root = json.RootElement;
                        if (root.ValueKind == JsonValueKind.Object && HasVersion(root, "schemaVersion", 1))
                            supported = new(HasVersion(root, "itemDetailVersion", 2), HasVersion(root, "itemEffectsVersion", 1));
                    }
                }
            }
            catch (OperationCanceledException) when (!linked.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException) { }
            linked.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(expected, Settings)) return new();
            receiverCapabilities = supported;
            capabilitySettings = expected;
            nextCapabilityCheck = CapabilityClock() + (supported.ExtendedItemDetails || supported.ItemEffects ? 300_000 : 60_000);
            Notify();
            return supported;
        }
        finally { capabilityGate.Release(); }
    }

    private static bool HasVersion(JsonElement root, string property, int expected) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int version) && version == expected;
}
